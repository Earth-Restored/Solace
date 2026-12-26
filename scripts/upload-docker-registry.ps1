#!/usr/bin/env pwsh
param(
    [Parameter(Mandatory = $true)][string]$Username,
    [string]$Registry = "ghcr.io",
    [string[]]$Projects = @("*"),
    [string[]]$Architectures = @("x64", "arm64", "arm32"),
    [string[]]$Tags = @("latest"),
    [string]$Version = "",
    [string]$InformationalVersion = "",
    [string]$SourceUrl = "",
    [string]$DigestOutputDir = "",
    [string]$DotnetChannel = "",
    [string]$ZigVersion = "",
    [int]$JavaMajorVersion = 0,
    [string]$BellSoftArm32Version = "",
    [int]$PostgresClientMajorVersion = 0,
    [switch]$UseGhaCache,
    [switch]$SkipLoginCheck
)

$toolchainVersionsPath = Join-Path $PSScriptRoot "toolchain-versions.json"
if (-not (Test-Path $toolchainVersionsPath)) {
    Write-Error "Toolchain versions file not found: $toolchainVersionsPath"
    exit 1
}
$toolchainVersions = Get-Content -Path $toolchainVersionsPath -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($DotnetChannel)) { $DotnetChannel = [string]$toolchainVersions.dotnetChannel }
if ([string]::IsNullOrWhiteSpace($ZigVersion)) { $ZigVersion = [string]$toolchainVersions.zigVersion }
if ($JavaMajorVersion -le 0) { $JavaMajorVersion = [int]$toolchainVersions.javaMajorVersion }
if ([string]::IsNullOrWhiteSpace($BellSoftArm32Version)) { $BellSoftArm32Version = [string]$toolchainVersions.bellSoftArm32Version }
if ($PostgresClientMajorVersion -le 0) { $PostgresClientMajorVersion = [int]$toolchainVersions.postgresClientMajorVersion }

$InformationPreference = 'Continue'

function CheckDockerRegistryLogin {
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)][string]$Registry
    )

    if ($Registry -like "localhost*" -or $Registry -like "127.0.0.1*") {
        Write-Verbose "Skipping login for local registry $Registry."
        return $true
    }

    Write-Verbose "Validating credentials for $Registry against the server..."

    $loginOutput = "EOF" | docker login $Registry 2>&1

    if ($LASTEXITCODE -eq 0) {
        Write-Verbose "Successfully authenticated to $Registry."
        return $true
    }
    else {
        Write-Verbose "Registry rejected the stored token (or none was found). Reason:`n$loginOutput"
        return $false
    }
}

function DockerRegistryLogin {
    [CmdletBinding()]
    param (
        [Parameter(Mandatory = $true)][string]$Registry,
        [Parameter(Mandatory = $true)][string]$Username
    )

    Write-Information "Initiating login for user '$Username' to $Registry..."

    $credential = Get-Credential -UserName $Username -Message "Enter your credentials for ${Registry}:"
    $token = $credential.GetNetworkCredential().Password

    Write-Verbose "Sending credentials to docker login..."
    $token | docker login $Registry -u $Username --password-stdin

    if ($LASTEXITCODE -ne 0) {
        Write-Error "Docker login failed for $Registry. Exiting script."
        exit 1
    }
    
    Write-Host "Successfully authenticated to $Registry!" -ForegroundColor Green
}

function Download-CachedFile {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Url,
        [Parameter(Mandatory = $true)][string]$DestinationPath,
        [Parameter(Mandatory = $true)][string]$Description
    )

    if (Test-Path $DestinationPath) {
        $item = Get-Item $DestinationPath
        if ($item.Length -gt 0) {
            Write-Host "Using cached $Description ($($item.FullName))" -ForegroundColor Cyan
            return
        }
        Remove-Item $DestinationPath -Force -ErrorAction SilentlyContinue
    }

    $destDir = Split-Path -Parent $DestinationPath
    if (-not (Test-Path $destDir)) {
        New-Item -ItemType Directory -Path $destDir -Force | Out-Null
    }

    $tmpPath = "$DestinationPath.tmp"
    if (Test-Path $tmpPath) {
        Remove-Item $tmpPath -Force -ErrorAction SilentlyContinue
    }

    Write-Information "Downloading $Description from $Url..."
    $curlCmd = Get-Command curl -ErrorAction SilentlyContinue
    if ($curlCmd) {
        & curl -fL --retry 5 --retry-delay 2 -C - -o $tmpPath $Url
        if ($LASTEXITCODE -ne 0) {
            & curl -fL --retry 5 --retry-delay 2 -o $tmpPath $Url
        }
    }
    else {
        Invoke-WebRequest -Uri $Url -OutFile $tmpPath
    }

    if (-not (Test-Path $tmpPath) -or (Get-Item $tmpPath).Length -eq 0) {
        Write-Error "Failed to download $Description from $Url"
        if (Test-Path $tmpPath) { Remove-Item $tmpPath -Force -ErrorAction SilentlyContinue }
        exit 1
    }

    Move-Item -Path $tmpPath -Destination $DestinationPath -Force
    Write-Host "Successfully downloaded $Description!" -ForegroundColor Green
}

function Ensure-JavaHostCache {
    [CmdletBinding()]
    param(
        [string[]]$Architectures,
        [string]$RepoRoot
    )

    $cacheDir = Join-Path $RepoRoot ".cache" "docker" "java"
    if (-not (Test-Path $cacheDir)) {
        New-Item -ItemType Directory -Path $cacheDir -Force | Out-Null
    }

    $rids = $Architectures | ForEach-Object {
        $arch = $_ -replace '^linux-', ''
        if ($arch -eq "arm32") { "linux-arm" } else { "linux-$arch" }
    }

    $targetArchs = $rids | ForEach-Object {
        switch ($_) {
            "linux-x64" { "amd64" }
            "linux-arm64" { "arm64" }
            "linux-arm" { "arm" }
            default { $_ -replace '^linux-', '' }
        }
    } | Select-Object -Unique

    foreach ($targetArch in $targetArchs) {
        $tarPath = Join-Path $cacheDir "jre${JavaMajorVersion}-$targetArch.tar.gz"
        $url = switch ($targetArch) {
            "amd64" { "https://api.adoptium.net/v3/binary/latest/$JavaMajorVersion/ga/linux/x64/jre/hotspot/normal/eclipse" }
            "arm64" { "https://api.adoptium.net/v3/binary/latest/$JavaMajorVersion/ga/linux/aarch64/jre/hotspot/normal/eclipse" }
            "arm" { "https://download.bell-sw.com/java/$BellSoftArm32Version/bellsoft-jre$BellSoftArm32Version-linux-arm32-vfp-hflt.tar.gz" }
            default {
                Write-Error "Unsupported architecture for Java ${JavaMajorVersion}: $targetArch"
                exit 1
            }
        }

        Download-CachedFile -Url $url -DestinationPath $tarPath -Description "Java $JavaMajorVersion JRE for $targetArch"
    }
}

function Ensure-ZigHostCache {
    [CmdletBinding()]
    param(
        [string]$RepoRoot
    )

    $cacheDir = Join-Path $RepoRoot ".cache" "docker" "zig"
    if (-not (Test-Path $cacheDir)) {
        New-Item -ItemType Directory -Path $cacheDir -Force | Out-Null
    }

    $osArch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture
    $zigArch = switch ($osArch) {
        'X64' { 'x86_64' }
        'Arm64' { 'aarch64' }
        'Arm' { 'armv7a' }
        default { 'x86_64' }
    }

    $zigFile = "zig-$zigArch-linux-$ZigVersion.tar.xz"
    $tarPath = Join-Path $cacheDir $zigFile
    $url = "https://ziglang.org/download/$ZigVersion/$zigFile"

    Download-CachedFile -Url $url -DestinationPath $tarPath -Description "Zig $ZigVersion for $zigArch"
}

function Push-Project {
    param(
        [Parameter(Mandatory = $true)][string]$ProjectName,
        [Parameter(Mandatory = $true)][string]$PackageName,
        [Parameter(Mandatory = $true)][bool]$AOT,
        [bool]$RequiresJava = $false,
        [bool]$RequiresPostgresClient = $false,
        [string[]]$Architectures = @("x64", "arm64", "arm32"),
        [string[]]$Tags = $script:Tags,
        [string]$Version = $script:Version,
        [string]$InformationalVersion = $script:InformationalVersion,
        [string]$SourceUrl = $script:SourceUrl,
        [string]$Username = $script:Username,
        [string]$Registry = $script:Registry,
        [string]$DigestOutputDir = $script:DigestOutputDir,
        [bool]$UseGhaCache = [bool]$script:UseGhaCache,
        [int]$MaxRetries = 3,
        [int]$WaitSeconds = 10
    )

    $rids = $Architectures | ForEach-Object {
        $arch = $_ -replace '^linux-', ''
        if ($arch -eq "arm32") { "linux-arm" } else { "linux-$arch" }
    }

    $csprojPath = Join-Path "src" $ProjectName "$ProjectName.csproj"
    $executableName = $ProjectName

    if (Test-Path $csprojPath) {
        [xml]$csprojXml = Get-Content -Path $csprojPath
        $assemblyNameNode = $csprojXml.SelectSingleNode("//AssemblyName")
        if ($assemblyNameNode -and -not [string]::IsNullOrWhiteSpace($assemblyNameNode.InnerText)) {
            $executableName = $assemblyNameNode.InnerText.Trim()
        }
    }

    $imageOwner = $Username.ToLowerInvariant()
    $imageBase = if ($Registry) { "$Registry/$imageOwner/solace-$PackageName" } else { "$imageOwner/solace-$PackageName" }
    $dockerfilePath = $null
    $metadataPath = $null

    $platforms = ($rids | ForEach-Object {
            switch ($_) {
                "linux-x64" { "linux/amd64" }
                "linux-arm64" { "linux/arm64" }
                "linux-arm" { "linux/arm/v7" }
                default { $_ -replace '^linux-', 'linux/' }
            }
        }) -join ","

    $useCustomDockerfile = $AOT -or $RequiresJava -or $RequiresPostgresClient
    $useAlpine = (-not $AOT) -and (-not $RequiresJava)

    if ($useCustomDockerfile) {
        $csprojCopyCommands = (Get-ChildItem -Path (Join-Path $repoRoot "src") -Filter "*.csproj" -Recurse |
            ForEach-Object {
                $relativePath = [System.IO.Path]::GetRelativePath($repoRoot, $_.FullName).Replace('\', '/')
                "COPY `"$relativePath`" `"$relativePath`""
            }) -join "`n"

        $javaDownloadStage = if ($RequiresJava) {
            @"
ARG TARGETARCH
RUN --mount=type=bind,from=java-cache,target=/var/cache/java \
    case "`$TARGETARCH" in \
        "amd64") TAR_PATH="/var/cache/java/jre${JavaMajorVersion}-amd64.tar.gz" ;; \
        "arm64") TAR_PATH="/var/cache/java/jre${JavaMajorVersion}-arm64.tar.gz" ;; \
        "arm")   TAR_PATH="/var/cache/java/jre${JavaMajorVersion}-arm.tar.gz" ;; \
        *)       echo "Unsupported architecture for Java ${JavaMajorVersion}: `$TARGETARCH" && exit 1 ;; \
    esac && \
    if [ ! -s "`$TAR_PATH" ]; then \
        echo "Error: Cached Java archive missing on host: `$TAR_PATH" && exit 1; \
    fi && \
    mkdir -p /java-root/opt/java/openjdk && \
    tar -xzf "`$TAR_PATH" -C /java-root/opt/java/openjdk --strip-components=1 && \
    chown -Rh 0:0 /java-root/opt && \
    find /java-root/opt -exec touch -h -d '@1700000000' {} +
"@
        }
        else { "" }

        $javaFinalStage = if ($RequiresJava) {
            @"
ENV JAVA_HOME=/opt/java/openjdk
ENV PATH="/opt/java/openjdk/bin:`${PATH}"
COPY --from=build /java-root/opt /opt
"@
        }
        else { "" }

        $postgresFinalStage = if ($RequiresPostgresClient) {
            if ($useAlpine) {
                @"
RUN apk add --no-cache postgresql$PostgresClientMajorVersion-client
"@
            }
            else {
                @"
ARG TARGETARCH
RUN --mount=type=cache,id=apt-cache-`$TARGETARCH,target=/var/cache/apt,sharing=locked \
    --mount=type=cache,id=apt-lists-`$TARGETARCH,target=/var/lib/apt/lists,sharing=locked \
    rm -f /etc/apt/apt.conf.d/docker-clean && \
    echo 'Binary::apt::APT::Keep-Downloaded-Packages "true";' > /etc/apt/apt.conf.d/keep-cache && \
    apt-get update && \
    if apt-cache show postgresql-client-$PostgresClientMajorVersion >/dev/null 2>&1; then \
        apt-get install -y --no-install-recommends postgresql-client-$PostgresClientMajorVersion; \
    else \
        apt-get install -y --no-install-recommends ca-certificates curl gnupg && \
        install -d /etc/apt/keyrings && \
        curl -fsSL https://www.postgresql.org/media/keys/ACCC4CF8.asc | gpg --dearmor -o /etc/apt/keyrings/postgresql.gpg && \
        . /etc/os-release && \
        echo "deb [signed-by=/etc/apt/keyrings/postgresql.gpg] http://apt.postgresql.org/pub/repos/apt `$VERSION_CODENAME-pgdg main" > /etc/apt/sources.list.d/pgdg.list && \
        apt-get update && \
        apt-get install -y --no-install-recommends postgresql-client-$PostgresClientMajorVersion; \
    fi
"@
            }
        }
        else { "" }

        $sourceLabelStage = if (-not [string]::IsNullOrWhiteSpace($SourceUrl)) {
            "LABEL org.opencontainers.image.source=`"$SourceUrl`""
        }
        else { "" }

        if ($AOT) {
            $dockerfileContent = @"
# syntax=docker/dockerfile:1
FROM --platform=`$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:$DotnetChannel-aot AS build
ARG BUILDARCH

RUN --mount=type=cache,id=apt-cache-`$BUILDARCH,target=/var/cache/apt,sharing=locked \
    --mount=type=cache,id=apt-lists-`$BUILDARCH,target=/var/lib/apt/lists,sharing=locked \
    --mount=type=bind,from=zig-cache,target=/var/cache/zig \
    rm -f /etc/apt/apt.conf.d/docker-clean && \
    echo 'Binary::apt::APT::Keep-Downloaded-Packages "true";' > /etc/apt/apt.conf.d/keep-cache && \
    apt-get update && apt-get install -y --no-install-recommends \
    xz-utils \
    llvm \
    && ZIG_ARCH=`$(uname -m) \
    && ZIG_FILE="zig-`$ZIG_ARCH-linux-$ZigVersion.tar.xz" \
    && ZIG_PATH="/var/cache/zig/`$ZIG_FILE" \
    && if [ ! -s "`$ZIG_PATH" ]; then \
           echo "Error: Cached Zig archive missing on host: `$ZIG_PATH" && exit 1; \
       fi \
    && tar -xJ -f "`$ZIG_PATH" -C /usr/local \
    && ln -sf /usr/local/zig-*/zig /usr/local/bin/zig

$javaDownloadStage

ENV NUGET_PACKAGES=/root/.nuget/packages
ENV ZIG_GLOBAL_CACHE_DIR=/root/.cache/zig

WORKDIR /src

COPY Directory.Build.props Directory.Packages.props nuget.config* global.json* ./
COPY libs* ./libs/
$csprojCopyCommands

ARG TARGETARCH

RUN --mount=type=cache,id=nuget-packages,target=/root/.nuget/packages,sharing=locked \
    --mount=type=cache,id=nuget-local-share,target=/root/.local/share/NuGet,sharing=locked \
    case "`$TARGETARCH" in \
        "amd64") RID="linux-x64" ;; \
        "arm64") RID="linux-arm64" ;; \
        "arm")   RID="linux-arm" ;; \
        *)       RID="linux-`$TARGETARCH" ;; \
    esac && \
    dotnet restore "src/$ProjectName/$ProjectName.csproj" \
        -p:Configuration=Release \
        -r `$RID \
        /p:PublishAot=true

COPY . .

ARG APP_VERSION=""
ARG APP_INFO_VERSION=""

RUN --mount=type=cache,id=nuget-packages,target=/root/.nuget/packages,sharing=locked \
    --mount=type=cache,id=nuget-local-share,target=/root/.local/share/NuGet,sharing=locked \
    --mount=type=cache,id=zig-cache-`$TARGETARCH,target=/root/.cache/zig,sharing=locked \
    case "`$TARGETARCH" in \
        "amd64") ZIG_TARGET="x86_64-linux-gnu.2.34"    RID="linux-x64" ;; \
        "arm64") ZIG_TARGET="aarch64-linux-gnu.2.34"   RID="linux-arm64" ;; \
        "arm")   ZIG_TARGET="arm-linux-gnueabihf.2.34" RID="linux-arm" ;; \
        *)       ZIG_TARGET="`$TARGETARCH-linux-gnu.2.34" RID="linux-`$TARGETARCH" ;; \
    esac && \
    printf '#!/bin/sh\nfor arg do\n  shift\n  case "`$arg" in\n    -pie|-Wl,-pie|-fuse-ld=*|-Wl,-fuse-ld=*|*--discard-all*|*--gc-sections*|*--icf*|--target=*)\n      ;;\n    *)\n      set -- "`$@" "`$arg"\n      ;;\n  esac\ndone\nexec zig cc -target %s "`$@"\n' "`$ZIG_TARGET" > /tmp/zig-cc && \
    chmod +x /tmp/zig-cc && \
    VERSION_ARGS="" && \
    if [ -n "`$APP_VERSION" ]; then VERSION_ARGS="`$VERSION_ARGS /p:Version=`$APP_VERSION"; fi && \
    if [ -n "`$APP_INFO_VERSION" ]; then VERSION_ARGS="`$VERSION_ARGS /p:InformationalVersion=`$APP_INFO_VERSION"; fi && \
    dotnet publish "src/$ProjectName/$ProjectName.csproj" -c Release -r `$RID --no-restore \
        `$VERSION_ARGS \
        /p:PublishAot=true \
        /p:OptimizationPreference=Size \
        /p:StripSymbols=true \
        /p:IlcFoldIdenticalMethodBodies=true \
        /p:UseSystemResourceKeys=true \
        /p:AutoreleasePoolSupport=false \
        /p:NativeDebugSymbols=false \
        /p:CppCompilerAndLinker=/tmp/zig-cc \
        /p:LinkerFlavor=lld \
        /p:ObjCopyName=llvm-objcopy \
        /p:PublishTrimmed=true \
        /p:EnableTrimAnalyzer=true \
        /p:TrimmerRemoveSymbols=true \
        /p:DebuggerSupport=false \
        /p:EnableUnsafeBinaryFormatterSerialization=false \
        /p:EnableUnsafeUTF7Encoding=false \
        /p:EventSourceSupport=false \
        /p:HttpActivityPropagationSupport=false \
        /p:MetadataUpdaterSupport=false \
        /p:EFCoreCompileQueries=false \
        /p:EFCorePrecompileQueries=false \
        /p:EFPrecompileQueriesStage=None \
        /p:EFScaffoldModelStage=None \
        -o /app/publish && \
    rm -f /app/publish/*.dbg /app/publish/*.pdb

FROM mcr.microsoft.com/dotnet/runtime-deps:$DotnetChannel-resolute-chiseled AS final
$sourceLabelStage
$postgresFinalStage
$javaFinalStage
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["./$executableName"]
"@
        }
        else {
            $ridPrefix = if ($useAlpine) { "linux-musl" } else { "linux" }
            $aspnetBaseTag = if ($useAlpine) { "$DotnetChannel-alpine" } else { "$DotnetChannel" }
            $dockerfileContent = @"
# syntax=docker/dockerfile:1
FROM --platform=`$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:$DotnetChannel AS build

$javaDownloadStage

ENV NUGET_PACKAGES=/root/.nuget/packages
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props nuget.config* global.json* ./
COPY libs* ./libs/
$csprojCopyCommands

ARG TARGETARCH

RUN --mount=type=cache,id=nuget-packages,target=/root/.nuget/packages,sharing=locked \
    --mount=type=cache,id=nuget-local-share,target=/root/.local/share/NuGet,sharing=locked \
    case "`$TARGETARCH" in \
        "amd64") RID="$ridPrefix-x64" ;; \
        "arm64") RID="$ridPrefix-arm64" ;; \
        "arm")   RID="$ridPrefix-arm" ;; \
        *)       RID="$ridPrefix-`$TARGETARCH" ;; \
    esac && \
    dotnet restore "src/$ProjectName/$ProjectName.csproj" -p:Configuration=Release -r `$RID

COPY . .

ARG TARGETARCH
ARG APP_VERSION=""
ARG APP_INFO_VERSION=""

RUN --mount=type=cache,id=nuget-packages,target=/root/.nuget/packages,sharing=locked \
    --mount=type=cache,id=nuget-local-share,target=/root/.local/share/NuGet,sharing=locked \
    case "`$TARGETARCH" in \
        "amd64") RID="$ridPrefix-x64" ;; \
        "arm64") RID="$ridPrefix-arm64" ;; \
        "arm")   RID="$ridPrefix-arm" ;; \
        *)       RID="$ridPrefix-`$TARGETARCH" ;; \
    esac && \
    VERSION_ARGS="" && \
    if [ -n "`$APP_VERSION" ]; then VERSION_ARGS="`$VERSION_ARGS /p:Version=`$APP_VERSION"; fi && \
    if [ -n "`$APP_INFO_VERSION" ]; then VERSION_ARGS="`$VERSION_ARGS /p:InformationalVersion=`$APP_INFO_VERSION"; fi && \
    dotnet publish "src/$ProjectName/$ProjectName.csproj" -c Release -r `$RID --no-self-contained -o /app/publish \
        `$VERSION_ARGS \
        /p:DebuggerSupport=false \
        /p:EnableUnsafeBinaryFormatterSerialization=false \
        /p:EnableUnsafeUTF7Encoding=false \
        /p:EventSourceSupport=false \
        /p:HttpActivityPropagationSupport=false \
        /p:MetadataUpdaterSupport=false \
        /p:EFCoreCompileQueries=false \
        /p:EFCorePrecompileQueries=false \
        /p:EFPrecompileQueriesStage=None \
        /p:EFScaffoldModelStage=None && \
    rm -rf /app/publish/BlazorDebugProxy

# since all components have a health check implemented using asp, aspnet is required instead of runtime
FROM mcr.microsoft.com/dotnet/aspnet:$aspnetBaseTag AS final
$sourceLabelStage
$postgresFinalStage
$javaFinalStage
WORKDIR /app
COPY --from=build /app/publish .
USER `$APP_UID
ENTRYPOINT ["dotnet", "$executableName.dll"]
"@
        }

        $dockerfilePath = [System.IO.Path]::GetTempFileName()
        Set-Content -Path $dockerfilePath -Value $dockerfileContent -Encoding UTF8
    }

    try {
        for ($attempt = 1; $attempt -le $MaxRetries; $attempt++) {
            if ($attempt -eq 1) {
                Write-Information "Publishing $ProjectName..."
            }
            else {
                Write-Information "Publishing $ProjectName (Attempt $attempt of $MaxRetries)..."
            }

            if ($useCustomDockerfile) {
                if (-not $metadataPath) {
                    $metadataPath = [System.IO.Path]::GetTempFileName()
                }
                $buildxArgs = @(
                    "buildx", "build",
                    "--platform", $platforms,
                    "--provenance=false",
                    "--sbom=false",
                    "--metadata-file", $metadataPath,
                    "-f", $dockerfilePath
                )

                if ($AOT) {
                    $buildxArgs += @("--build-context", "zig-cache=$(Join-Path $repoRoot '.cache' 'docker' 'zig')")
                }

                if ($RequiresJava) {
                    $buildxArgs += @("--build-context", "java-cache=$(Join-Path $repoRoot '.cache' 'docker' 'java')")
                }

                if (-not [string]::IsNullOrWhiteSpace($Version)) {
                    $buildxArgs += @("--build-arg", "APP_VERSION=$Version")
                }

                if (-not [string]::IsNullOrWhiteSpace($InformationalVersion)) {
                    $buildxArgs += @("--build-arg", "APP_INFO_VERSION=$InformationalVersion")
                }

                foreach ($tag in $Tags) {
                    $buildxArgs += @("-t", "${imageBase}:${tag}")
                }

                if ($UseGhaCache) {
                    $buildxArgs += @(
                        "--cache-from", "type=gha,scope=solace-$PackageName",
                        "--cache-to", "type=gha,mode=max,scope=solace-$PackageName"
                    )
                }

                $buildxArgs += @("--push", ".")
                & docker @buildxArgs
            }
            else {
                $containerRids = if ($useAlpine) {
                    $rids | ForEach-Object { $_ -replace '^linux-', 'linux-musl-' }
                }
                else {
                    $rids
                }
                $ridsJoined = $containerRids -join ';'
                $tagsJoined = $Tags -join ';'
                $arguments = @(
                    "publish", "src/$ProjectName/$ProjectName.csproj",
                    "-c", "Release",
                    "/p:RuntimeIdentifiers=`"$ridsJoined`"",
                    "/p:DebuggerSupport=false",
                    "/p:EnableUnsafeBinaryFormatterSerialization=false",
                    "/p:EnableUnsafeUTF7Encoding=false",
                    "/p:EventSourceSupport=false",
                    "/p:HttpActivityPropagationSupport=false",
                    "/p:MetadataUpdaterSupport=false",
                    "/p:EFCoreCompileQueries=false",  # pretty broken, does not respect lang version for some reason (does not recognize [with(...)]), todo: enabled when it's fixed, same for the three bellow
                    "/p:EFCorePrecompileQueries=false",
                    "/p:EFPrecompileQueriesStage=None",
                    "/p:EFScaffoldModelStage=None",
                    "/t:PublishContainer",
                    "-p:ContainerRegistry=$Registry",
                    "-p:ContainerRepository=$imageOwner/solace-$PackageName",
                    "-p:ContainerImageTags=`"$tagsJoined`"",
                    "-p:ContainerRuntimeIdentifiers=`"$ridsJoined`"",
                    "-p:ContainerRepositoryInsecure=true"
                )
                if ($useAlpine) {
                    $arguments += "-p:ContainerFamily=alpine"
                }
                if (-not [string]::IsNullOrWhiteSpace($Version)) {
                    $arguments += "/p:Version=$Version"
                }
                if (-not [string]::IsNullOrWhiteSpace($InformationalVersion)) {
                    $arguments += "/p:InformationalVersion=$InformationalVersion"
                }
                dotnet @arguments
            }

            if ($LASTEXITCODE -eq 0) {
                Write-Host "Successfully published $ProjectName!" -ForegroundColor Green

                if (-not [string]::IsNullOrWhiteSpace($DigestOutputDir)) {
                    $digest = $null
                    if ($metadataPath -and (Test-Path $metadataPath)) {
                        try {
                            $meta = Get-Content -Path $metadataPath -Raw | ConvertFrom-Json
                            $digest = $meta.'containerimage.digest'
                        }
                        catch {
                            Write-Warning "Could not parse buildx metadata file for ${ProjectName}: $_"
                        }
                    }

                    if ([string]::IsNullOrWhiteSpace($digest)) {
                        $primaryRef = "${imageBase}:$($Tags[0])"
                        $rawDigest = (& docker buildx imagetools inspect $primaryRef --format '{{json .Manifest.Digest}}' 2>$null)
                        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($rawDigest)) {
                            $digest = ($rawDigest | Out-String).Trim().Trim('"')
                        }
                    }

                    if (-not [string]::IsNullOrWhiteSpace($digest)) {
                        if (-not (Test-Path $DigestOutputDir)) {
                            New-Item -ItemType Directory -Path $DigestOutputDir -Force | Out-Null
                        }

                        $digestRecord = [ordered]@{
                            packageName = $PackageName
                            image       = "${imageBase}@${digest}"
                            digest      = $digest
                        }
                        $digestFile = Join-Path $DigestOutputDir "digest-$PackageName.json"
                        $digestRecord | ConvertTo-Json | Set-Content -Path $digestFile -Encoding UTF8
                        Write-Information "Wrote digest for $PackageName -> $digestFile ($digest)"
                    }
                    else {
                        Write-Error "Could not determine pushed digest for $ProjectName."
                        exit 1
                    }
                }

                return
            }

            if ($attempt -lt $MaxRetries) {
                Write-Warning "Publish failed for $ProjectName. Waiting $WaitSeconds seconds before retry..."
                Start-Sleep -Seconds $WaitSeconds
            }
        }

        Write-Error "Failed to publish $ProjectName after $MaxRetries attempts."
        exit 1
    }
    finally {
        if ($dockerfilePath -and (Test-Path $dockerfilePath)) {
            Remove-Item $dockerfilePath -ErrorAction SilentlyContinue
        }
        if ($metadataPath -and (Test-Path $metadataPath)) {
            Remove-Item $metadataPath -ErrorAction SilentlyContinue
        }
    }
}

if (-not $SkipLoginCheck) {
    Write-Information "Checking existing Docker authentication for $Registry..."
    $isLoggedIn = CheckDockerRegistryLogin -Registry $Registry

    if ($isLoggedIn) {
        Write-Host "Already authenticated to $Registry. No action needed." -ForegroundColor Cyan
    }
    else {
        Write-Information "Active session not found or invalid."
        DockerRegistryLogin -Registry $Registry -Username $Username
    }
}

$imagesManifestPath = Join-Path $PSScriptRoot "images.json"
if (-not (Test-Path $imagesManifestPath)) {
    Write-Error "Image manifest not found: $imagesManifestPath"
    exit 1
}

$projectList = (Get-Content -Path $imagesManifestPath -Raw | ConvertFrom-Json) | ForEach-Object {
    [pscustomobject]@{
        ProjectName = [string]$_.projectName
        PackageName = [string]$_.packageName
        AOT = [bool]$_.aot
        RequiresJava = [bool]$_.requiresJava
        RequiresPostgresClient = [bool]$_.requiresPostgresClient
    }
}

$selectedProjects = $projectList | Where-Object {
    $item = $_
    $matched = $false
    foreach ($pattern in $Projects) {
        if ($item.ProjectName -like $pattern -or $item.PackageName -like $pattern) {
            $matched = $true
            break
        }
    }
    $matched
}

if (-not [string]::IsNullOrWhiteSpace($DigestOutputDir)) {
    $DigestOutputDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DigestOutputDir)
}

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

try {
    if ($selectedProjects.Count -eq 0) {
        Write-Warning "No projects matched your filter: $Projects"
        exit 0
    }

    $requiresJava = ($selectedProjects | Where-Object { $_.RequiresJava }).Count -gt 0
    $requiresAot = ($selectedProjects | Where-Object { $_.AOT }).Count -gt 0

    if ($requiresJava) {
        Ensure-JavaHostCache -Architectures $Architectures -RepoRoot $repoRoot
    }

    if ($requiresAot) {
        Ensure-ZigHostCache -RepoRoot $repoRoot
    }

    foreach ($project in $selectedProjects) {
        Push-Project -ProjectName $project.ProjectName -PackageName $project.PackageName -AOT $project.AOT -RequiresJava $project.RequiresJava -RequiresPostgresClient $project.RequiresPostgresClient -Architectures $Architectures
    }
}
finally {
    Pop-Location
}