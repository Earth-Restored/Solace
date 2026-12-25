#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Cross-compiles native Android Bionic dependencies for Solace.Mobile.Android:
      - libandroid-shmem.so (SysV shared memory shim over ashmem/memfd)
      - libjava_launcher.so (W^X-compliant OpenJDK launcher via libjli.so)
      - PostgreSQL (version from scripts/toolchain-versions.json; libpostgres.so, libinitdb.so, libpg_isready.so,
                         libpg_dump.so, libpg_restore.so, libpq.so,
                         plpgsql/snowball/conversion_procs, and postgres-share.tar.gz)
      - Bundled headless Android Bionic JRE 21 (jre21-<abi>.tar.gz + cacerts)
.EXAMPLE
    ./scripts/build-android-deps.ps1
    ./scripts/build-android-deps.ps1 -Abis x86_64
#>
param(
    [string]$PgVersion = "",
    [int]$AndroidApi = 29,
    [string[]]$Abis = @("x86_64", "arm64-v8a"),
    [int]$Jobs = [Environment]::ProcessorCount,
    [string]$AndroidNdkHome = $env:ANDROID_NDK_HOME,
    [string]$TermuxMirror = "https://mirror.fcix.net/termux/termux-main"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($PgVersion)) {
    $toolchainVersionsPath = Join-Path $PSScriptRoot "toolchain-versions.json"
    if (-not (Test-Path $toolchainVersionsPath)) {
        throw "Toolchain versions file not found: $toolchainVersionsPath"
    }
    $toolchainVersions = Get-Content -Path $toolchainVersionsPath -Raw | ConvertFrom-Json
    $PgVersion = [string]$toolchainVersions.postgresVersion
}

function Invoke-Checked {
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [string[]]$Arguments = @()
    )
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code ${LASTEXITCODE}: $FilePath $($Arguments -join ' ')"
    }
}

function Update-FileText {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$OldValue,
        [Parameter(Mandatory)][string]$NewValue,
        [switch]$FirstOnly,
        [switch]$Optional
    )
    $text = [System.IO.File]::ReadAllText($Path)
    if (-not $text.Contains($OldValue)) {
        if ($Optional) {
            return
        }
        throw "Expected text not found in ${Path}: $OldValue"
    }
    if ($FirstOnly) {
        $idx = $text.IndexOf($OldValue, [System.StringComparison]::Ordinal)
        $updated = $text.Substring(0, $idx) + $NewValue + $text.Substring($idx + $OldValue.Length)
    } else {
        $updated = $text.Replace($OldValue, $NewValue)
    }
    [System.IO.File]::WriteAllText($Path, $updated, (New-Object System.Text.UTF8Encoding($false)))
}

function Get-TermuxDeb {
    param(
        [Parameter(Mandatory)][string]$PoolSubPath,
        [Parameter(Mandatory)][string]$PackagePrefix,
        [Parameter(Mandatory)][string]$TermuxArch,
        [Parameter(Mandatory)][string]$DestinationPath
    )
    if (Test-Path $DestinationPath) {
        return
    }

    $dirUrl = "$TermuxMirror/pool/main/$PoolSubPath/"
    $listing = (& curl -fsSL $dirUrl) -join "`n"
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to query Termux package index: $dirUrl"
    }

    $pattern = "href=""(" + [regex]::Escape($PackagePrefix) + "_[^""]+_" + [regex]::Escape($TermuxArch) + "\.deb)"""
    $debMatches = [regex]::Matches($listing, $pattern)
    if ($debMatches.Count -eq 0) {
        throw "No matching .deb found for ${PackagePrefix} (${TermuxArch}) at $dirUrl"
    }

    $fileName = $debMatches[$debMatches.Count - 1].Groups[1].Value
    $downloadUrl = "$dirUrl$fileName"
    $partialPath = "$DestinationPath.part"
    Write-Host "==> Downloading $fileName..."
    Invoke-Checked curl @("-fL", "-C", "-", "--speed-limit", "20000", "--speed-time", "20", "--retry", "5", $downloadUrl, "-o", $partialPath)
    Move-Item -Force $partialPath $DestinationPath
}

function Expand-DebData {
    param(
        [Parameter(Mandatory)][string]$DebPath,
        [Parameter(Mandatory)][string]$ExtractDir
    )
    if (Test-Path $ExtractDir) {
        Remove-Item -Recurse -Force $ExtractDir
    }
    New-Item -ItemType Directory -Force -Path $ExtractDir | Out-Null
    Push-Location $ExtractDir
    try {
        Invoke-Checked ar @("x", $DebPath)
        $dataArchive = Get-ChildItem -File -Filter "data.tar.*" | Select-Object -First 1
        if ($null -eq $dataArchive) {
            throw "No data.tar.* found in $DebPath"
        }
        Invoke-Checked tar @("-xf", $dataArchive.FullName)
    } finally {
        Pop-Location
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

if ([string]::IsNullOrWhiteSpace($AndroidNdkHome)) {
    $ndkCandidates = @()
    if (-not [string]::IsNullOrWhiteSpace($env:ANDROID_HOME) -and (Test-Path (Join-Path $env:ANDROID_HOME "ndk"))) {
        $ndkCandidates += Get-ChildItem (Join-Path $env:ANDROID_HOME "ndk") -Directory
    } elseif (Test-Path (Join-Path $HOME "Android/Sdk/ndk")) {
        $ndkCandidates += Get-ChildItem (Join-Path $HOME "Android/Sdk/ndk") -Directory
    }
    $AndroidNdkHome = ($ndkCandidates | Sort-Object Name | Select-Object -Last 1)?.FullName
}

if ([string]::IsNullOrWhiteSpace($AndroidNdkHome) -or -not (Test-Path $AndroidNdkHome)) {
    throw "ANDROID_NDK_HOME not found. Install Android NDK (r27+) or pass -AndroidNdkHome."
}

$toolchain = Join-Path $AndroidNdkHome "toolchains/llvm/prebuilt/linux-x86_64"
$workDir = Join-Path $repoRoot ".android-deps-build"
$srcDir = Join-Path $workDir "src"
$outRoot = Join-Path $repoRoot "src/Solace.Mobile.Android/NativeDeps"

New-Item -ItemType Directory -Force -Path $srcDir, (Join-Path $outRoot "jniLibs"), (Join-Path $outRoot "assets") | Out-Null

Write-Host "==> Using NDK: $AndroidNdkHome"
Write-Host "==> PostgreSQL: $PgVersion, Android API: $AndroidApi, ABIs: $($Abis -join ', ')"

# 1. Download sources (cached in .android-deps-build/src)
$shmemSrc = Join-Path $srcDir "libandroid-shmem"
if (-not (Test-Path $shmemSrc)) {
    Write-Host "==> Cloning termux/libandroid-shmem..."
    Invoke-Checked git @("clone", "--depth", "1", "https://github.com/termux/libandroid-shmem.git", $shmemSrc)
}

$pgTarball = Join-Path $srcDir "postgresql-$PgVersion.tar.gz"
if (-not (Test-Path $pgTarball)) {
    Write-Host "==> Downloading postgresql-$PgVersion.tar.gz..."
    Invoke-Checked curl @("-fL", "https://ftp.postgresql.org/pub/source/v$PgVersion/postgresql-$PgVersion.tar.gz", "-o", $pgTarball)
}

$pgSrcBase = Join-Path $srcDir "postgresql-$PgVersion"
if (-not (Test-Path $pgSrcBase)) {
    Write-Host "==> Extracting postgresql-$PgVersion.tar.gz..."
    Invoke-Checked tar @("-xzf", $pgTarball, "-C", $srcDir)

    # Android Bionic does not support versioned .so.5 names in jniLibs; use unversioned libpq.so SONAME.
    $makefileShlib = Join-Path $pgSrcBase "src/Makefile.shlib"
    Update-FileText -Path $makefileShlib -OldValue "shlib`t`t`t= lib`$(NAME)`$(DLSUFFIX).`$(SO_MAJOR_VERSION).`$(SO_MINOR_VERSION)" -NewValue "shlib`t`t`t= lib`$(NAME)`$(DLSUFFIX)" -Optional
    Update-FileText -Path $makefileShlib -OldValue "shlib_major`t`t= lib`$(NAME)`$(DLSUFFIX).`$(SO_MAJOR_VERSION)" -NewValue "shlib_major`t`t= lib`$(NAME)`$(DLSUFFIX)" -Optional
    Update-FileText -Path $makefileShlib -OldValue "soname`t`t`t= `$(shlib_major)" -NewValue "soname`t`t`t= lib`$(NAME)`$(DLSUFFIX)" -Optional

    # Patch initdb to look for libpostgres.so (Android nativeLibraryDir only extracts lib*.so) and default DSM to mmap.
    $initdbC = Join-Path $pgSrcBase "src/bin/initdb/initdb.c"
    Update-FileText -Path $initdbC -OldValue 'find_other_exec(argv0, "postgres",' -NewValue 'find_other_exec(argv0, "libpostgres.so",'
    Update-FileText -Path $initdbC -OldValue '#if defined(HAVE_SHM_OPEN) && !defined(__sun__)' -NewValue "#ifdef __ANDROID__`n`treturn `"mmap`";`n#elif defined(HAVE_SHM_OPEN) && !defined(__sun__)"

    # Disable POSIX shm_open on __ANDROID__ and default dynamic_shared_memory_type to mmap.
    $dsmImplH = Join-Path $pgSrcBase "src/include/storage/dsm_impl.h"
    Update-FileText -Path $dsmImplH -OldValue "#ifdef HAVE_SHM_OPEN`n#define USE_DSM_POSIX" -NewValue "#if defined(HAVE_SHM_OPEN) && !defined(__ANDROID__)`n#define USE_DSM_POSIX"
    Update-FileText -Path $dsmImplH -OldValue "#ifndef DEFAULT_DYNAMIC_SHARED_MEMORY_TYPE`n#define DEFAULT_DYNAMIC_SHARED_MEMORY_TYPE`t`tDSM_IMPL_SYSV`n#endif" -NewValue "#ifdef __ANDROID__`n#define DEFAULT_DYNAMIC_SHARED_MEMORY_TYPE`t`tDSM_IMPL_MMAP`n#elif !defined(DEFAULT_DYNAMIC_SHARED_MEMORY_TYPE)`n#define DEFAULT_DYNAMIC_SHARED_MEMORY_TYPE`t`tDSM_IMPL_SYSV`n#endif"

    # Allow PGSHARE and PGLIB environment variables to relocate share/ and lib/ inside Android filesDir.
    $pathC = Join-Path $pgSrcBase "src/port/path.c"
    Update-FileText -Path $pathC -FirstOnly -OldValue 'make_relative_path(ret_path, PGSHAREDIR, PGBINDIR, my_exec_path);' -NewValue "const char *env = getenv(`"PGSHARE`");`n`tif (env && env[0]) { strlcpy(ret_path, env, MAXPGPATH); return; }`n`tmake_relative_path(ret_path, PGSHAREDIR, PGBINDIR, my_exec_path);"
    Update-FileText -Path $pathC -FirstOnly -OldValue 'make_relative_path(ret_path, PKGLIBDIR, PGBINDIR, my_exec_path);' -NewValue "const char *env = getenv(`"PGLIB`");`n`tif (env && env[0]) { strlcpy(ret_path, env, MAXPGPATH); return; }`n`tmake_relative_path(ret_path, PKGLIBDIR, PGBINDIR, my_exec_path);"
}

# Patch libandroid-shmem to use TMPDIR instead of /tmp (which does not exist on Android)
$shmemC = Join-Path $shmemSrc "shmem.c"
Update-FileText -Path $shmemC -Optional -OldValue 'sprintf(symlink_path, ASHV_KEY_SYMLINK_PATH, key);' -NewValue 'const char *tmpdir = getenv("TMPDIR"); snprintf(symlink_path, sizeof(symlink_path), "%s/ashv_key_%d", (tmpdir && tmpdir[0]) ? tmpdir : "/data/local/tmp", key);'

$zicExe = if ($env:ZIC) { $env:ZIC } elseif (Get-Command zic -ErrorAction SilentlyContinue) { (Get-Command zic).Source } else { "/usr/sbin/zic" }
$sharePacked = $false

foreach ($abi in $Abis) {
    $triple = switch ($abi) {
        "arm64-v8a" { "aarch64-linux-android" }
        "x86_64"    { "x86_64-linux-android" }
        default     { throw "Unsupported ABI: $abi" }
    }

    Write-Host ""
    Write-Host "============================================================"
    Write-Host "==> Building native deps for $abi ($triple, API $AndroidApi)"
    Write-Host "============================================================"

    $cc = Join-Path $toolchain "bin/$triple$AndroidApi-clang"
    $cxx = Join-Path $toolchain "bin/$triple$AndroidApi-clang++"
    $ar = Join-Path $toolchain "bin/llvm-ar"
    $ranlib = Join-Path $toolchain "bin/llvm-ranlib"
    $strip = Join-Path $toolchain "bin/llvm-strip"
    $nm = Join-Path $toolchain "bin/llvm-nm"

    $abiBuild = Join-Path $workDir "build-$abi"
    $abiPrefix = Join-Path $workDir "prefix-$abi"
    $abiJni = Join-Path $outRoot "jniLibs/$abi"

    New-Item -ItemType Directory -Force -Path $abiBuild, (Join-Path $abiPrefix "lib"), (Join-Path $abiPrefix "include/sys"), $abiJni | Out-Null

    # 2. Build libandroid-shmem.so
    Write-Host "==> [$abi] Compiling libandroid-shmem.so..."
    Invoke-Checked $cc @(
        "-shared", "-fPIC", "-O2",
        '-D_PATH_TMP="/data/local/tmp/"',
        "-Wl,-soname,libandroid-shmem.so",
        "-Wl,-z,max-page-size=16384",
        "-I$shmemSrc",
        $shmemC,
        "-o", (Join-Path $abiPrefix "lib/libandroid-shmem.so"),
        "-llog", "-landroid"
    )
    Copy-Item (Join-Path $shmemSrc "shm.h") (Join-Path $abiPrefix "include/sys/shm.h") -Force

    # 2b. Build W^X-compliant libjava_launcher.so (dlopens $JAVA_HOME/lib/libjli.so -> JLI_Launch)
    Write-Host "==> [$abi] Compiling libjava_launcher.so..."
    $javaLauncherC = Join-Path $repoRoot "src/Solace.Mobile.Android/Native/java_launcher.c"
    Invoke-Checked $cc @(
        "-O2", "-fPIE", "-pie",
        "-Wl,-z,max-page-size=16384",
        $javaLauncherC,
        "-o", (Join-Path $abiJni "libjava_launcher.so"),
        "-ldl"
    )

    # 3. Cross-compile PostgreSQL
    $pgBuild = Join-Path $abiBuild "postgresql"
    if (Test-Path $pgBuild) {
        Remove-Item -Recurse -Force $pgBuild
    }
    New-Item -ItemType Directory -Force -Path $pgBuild | Out-Null

    Write-Host "==> [$abi] Configuring PostgreSQL $PgVersion..."
    Push-Location $pgBuild
    try {
        $prevEnv = @{
            CC = $env:CC; CXX = $env:CXX; AR = $env:AR; RANLIB = $env:RANLIB; NM = $env:NM
            CFLAGS = $env:CFLAGS; LDFLAGS = $env:LDFLAGS; LIBS = $env:LIBS; ZIC = $env:ZIC
            ac_cv_func_shm_open = $env:ac_cv_func_shm_open
            ac_cv_func_sync_file_range = $env:ac_cv_func_sync_file_range
            ac_cv_search_shm_open = $env:ac_cv_search_shm_open
        }
        try {
            $env:CC = $cc
            $env:CXX = $cxx
            $env:AR = $ar
            $env:RANLIB = $ranlib
            $env:NM = $nm
            $env:CFLAGS = "-O2 -fPIE -I$(Join-Path $abiPrefix 'include') -Wno-error=implicit-function-declaration"
            $env:LDFLAGS = "-pie -Wl,--export-dynamic -L$(Join-Path $abiPrefix 'lib') -Wl,-z,max-page-size=16384"
            $env:LIBS = "-landroid-shmem -lm"
            $env:ZIC = $zicExe
            $env:ac_cv_func_shm_open = "no"
            $env:ac_cv_func_sync_file_range = "no"
            $env:ac_cv_search_shm_open = "no"

            Invoke-Checked (Join-Path $pgSrcBase "configure") @(
                "--host=$triple",
                "--prefix=/usr",
                "--without-readline",
                "--without-icu",
                "--without-lz4",
                "--without-zstd",
                "--without-openssl",
                "--without-ldap",
                "--without-pam",
                "--without-perl",
                "--without-python",
                "--without-tcl",
                "--without-bonjour",
                "--without-systemd",
                "--with-zlib",
                "--disable-rpath",
                "--disable-nls"
            )
        } finally {
            foreach ($kv in $prevEnv.GetEnumerator()) {
                if ($null -eq $kv.Value) {
                    Remove-Item "Env:$($kv.Key)" -ErrorAction SilentlyContinue
                } else {
                    Set-Item "Env:$($kv.Key)" $kv.Value
                }
            }
        }

        # Ensure HAVE_SHM_OPEN is unset in pg_config.h
        $pgConfigH = Join-Path $pgBuild "src/include/pg_config.h"
        $filteredLines = Get-Content $pgConfigH | Where-Object { $_ -notmatch '#define HAVE_SHM_OPEN' }
        [System.IO.File]::WriteAllLines($pgConfigH, [string[]]$filteredLines, (New-Object System.Text.UTF8Encoding($false)))

        Write-Host "==> [$abi] Building PostgreSQL $PgVersion (using $Jobs jobs)..."
        Invoke-Checked make @("-j$Jobs", "-C", "src/port")
        Invoke-Checked make @("-j$Jobs", "-C", "src/common")
        Invoke-Checked make @("-j$Jobs", "-C", "src/backend")
        Invoke-Checked make @("-j$Jobs", "-C", "src/interfaces/libpq")
        Invoke-Checked make @("-j$Jobs", "-C", "src/bin/initdb")
        Invoke-Checked make @("-j$Jobs", "-C", "src/bin/scripts", "pg_isready")
        Invoke-Checked make @("-j$Jobs", "-C", "src/bin/pg_dump")
        Invoke-Checked make @("-j$Jobs", "-C", "src/pl/plpgsql/src")
        Invoke-Checked make @("-j$Jobs", "-C", "src/backend/snowball")
        Invoke-Checked make @("-j$Jobs", "-C", "src/backend/utils/mb/conversion_procs")
        Invoke-Checked make @("-j$Jobs", "-C", "src/timezone")

        Write-Host "==> [$abi] Staging PostgreSQL install tree..."
        $stage = Join-Path $abiBuild "stage"
        if (Test-Path $stage) {
            Remove-Item -Recurse -Force $stage
        }
        Invoke-Checked make @("-C", "src/backend", "install", "DESTDIR=$stage")
        Invoke-Checked make @("-C", "src/backend/snowball", "install", "DESTDIR=$stage")
        Invoke-Checked make @("-C", "src/backend/utils/mb/conversion_procs", "install", "DESTDIR=$stage")
        Copy-Item "src/include/catalog/postgres.bki", "src/include/catalog/system_constraints.sql" (Join-Path $stage "usr/share/postgresql") -Force
        Invoke-Checked make @("-C", "src/interfaces/libpq", "install", "DESTDIR=$stage")
        Invoke-Checked make @("-C", "src/bin/initdb", "install", "DESTDIR=$stage")
        Invoke-Checked make @("-C", "src/bin/pg_dump", "install", "DESTDIR=$stage")
        Invoke-Checked make @("-C", "src/pl/plpgsql/src", "install", "DESTDIR=$stage")
        Invoke-Checked make @("-C", "src/timezone", "install", "DESTDIR=$stage")
        Copy-Item "src/bin/scripts/pg_isready" (Join-Path $stage "usr/bin/pg_isready") -Force
    } finally {
        Pop-Location
    }

    # 4. Copy & strip executables as lib*.so into jniLibs/<abi> (Android W^X compliant)
    Write-Host "==> [$abi] Copying stripped binaries into $abiJni..."
    $binMap = @{
        (Join-Path $abiPrefix "lib/libandroid-shmem.so") = "libandroid-shmem.so"
        (Join-Path $stage "usr/lib/libpq.so")            = "libpq.so"
        (Join-Path $stage "usr/bin/postgres")            = "libpostgres.so"
        (Join-Path $stage "usr/bin/initdb")              = "libinitdb.so"
        (Join-Path $stage "usr/bin/pg_isready")          = "libpg_isready.so"
        (Join-Path $stage "usr/bin/pg_dump")             = "libpg_dump.so"
        (Join-Path $stage "usr/bin/pg_restore")          = "libpg_restore.so"
    }
    $stripTargets = @()
    foreach ($entry in $binMap.GetEnumerator()) {
        $dst = Join-Path $abiJni $entry.Value
        Copy-Item $entry.Key $dst -Force
        $stripTargets += $dst
    }
    Invoke-Checked $strip (@("--strip-unneeded") + $stripTargets)

    $pgLibDir = Join-Path $stage "usr/lib/postgresql"
    if (Test-Path $pgLibDir) {
        $moduleSos = Get-ChildItem $pgLibDir -Filter "*.so" | ForEach-Object { $_.FullName }
        if ($moduleSos.Count -gt 0) {
            Invoke-Checked $strip (@("--strip-unneeded") + $moduleSos)
        }
        Invoke-Checked tar @("-czf", (Join-Path $outRoot "assets/postgres-lib-$abi.tar.gz"), "-C", $pgLibDir, ".")
    }

    if (-not $sharePacked) {
        Write-Host "==> Packing postgres-share.tar.gz..."
        Invoke-Checked tar @("-czf", (Join-Path $outRoot "assets/postgres-share.tar.gz"), "-C", (Join-Path $stage "usr/share/postgresql"), ".")
        $sharePacked = $true
    }

    # 5. Bundle headless Android Bionic JRE 21 + required Termux shared libs + cacerts
    $termuxArch = switch ($abi) {
        "arm64-v8a" { "aarch64" }
        "x86_64"    { "x86_64" }
        default     { throw "Unsupported ABI: $abi" }
    }

    $jreArchiveOut = Join-Path $outRoot "assets/jre21-$abi.tar.gz"
    Write-Host "==> [$abi] Preparing bundled JRE 21 ($termuxArch)..."
    $jdkDeb = Join-Path $srcDir "openjdk-21_$abi.deb"
    $spawnDeb = Join-Path $srcDir "libandroid-spawn_$abi.deb"
    $zlibDeb = Join-Path $srcDir "zlib_$abi.deb"
    $iconvDeb = Join-Path $srcDir "libiconv_$abi.deb"
    $cacertsDeb = Join-Path $srcDir "ca-certificates-java_all.deb"

    Get-TermuxDeb -PoolSubPath "o/openjdk-21" -PackagePrefix "openjdk-21" -TermuxArch $termuxArch -DestinationPath $jdkDeb
    Get-TermuxDeb -PoolSubPath "liba/libandroid-spawn" -PackagePrefix "libandroid-spawn" -TermuxArch $termuxArch -DestinationPath $spawnDeb
    Get-TermuxDeb -PoolSubPath "z/zlib" -PackagePrefix "zlib" -TermuxArch $termuxArch -DestinationPath $zlibDeb
    Get-TermuxDeb -PoolSubPath "libi/libiconv" -PackagePrefix "libiconv" -TermuxArch $termuxArch -DestinationPath $iconvDeb
    Get-TermuxDeb -PoolSubPath "c/ca-certificates-java" -PackagePrefix "ca-certificates-java" -TermuxArch "all" -DestinationPath $cacertsDeb

    $jreWork = Join-Path $abiBuild "jre21"
    if (Test-Path $jreWork) {
        Remove-Item -Recurse -Force $jreWork
    }
    $jreStage = Join-Path $jreWork "stage"
    New-Item -ItemType Directory -Force -Path $jreStage | Out-Null

    Expand-DebData -DebPath $jdkDeb -ExtractDir (Join-Path $jreWork "jdk")
    Expand-DebData -DebPath $spawnDeb -ExtractDir (Join-Path $jreWork "spawn")
    Expand-DebData -DebPath $zlibDeb -ExtractDir (Join-Path $jreWork "zlib")
    Expand-DebData -DebPath $iconvDeb -ExtractDir (Join-Path $jreWork "iconv")
    Expand-DebData -DebPath $cacertsDeb -ExtractDir (Join-Path $jreWork "cacerts")

    $termuxPrefix = "data/data/com.termux/files/usr"
    $jdkRoot = Join-Path $jreWork "jdk/$termuxPrefix/lib/jvm/java-21-openjdk"
    $jdkSecurityDir = Join-Path $jdkRoot "lib/security"
    $jdkCacerts = Get-ChildItem -LiteralPath $jdkSecurityDir -Force | Where-Object Name -eq "cacerts"
    if ($null -ne $jdkCacerts) {
        Remove-Item -LiteralPath $jdkCacerts.FullName -Force
    }

    Copy-Item (Join-Path $jdkRoot "lib") (Join-Path $jreStage "lib") -Recurse -Force
    Copy-Item (Join-Path $jdkRoot "conf") (Join-Path $jreStage "conf") -Recurse -Force
    Copy-Item (Join-Path $jdkRoot "release") (Join-Path $jreStage "release") -Force

    foreach ($removeRel in @("lib/ct.sym", "lib/src.zip", "lib/security/cacerts")) {
        $removePath = Join-Path $jreStage $removeRel
        if (Test-Path $removePath) {
            Remove-Item $removePath -Force
        }
    }

    Invoke-Checked cp @("-L", (Join-Path $jreWork "spawn/$termuxPrefix/lib/libandroid-spawn.so"), (Join-Path $jreStage "lib/libandroid-spawn.so"))
    Invoke-Checked cp @("-L", (Join-Path $jreWork "zlib/$termuxPrefix/lib/libz.so.1"), (Join-Path $jreStage "lib/libz.so.1"))
    Invoke-Checked cp @("-L", (Join-Path $jreWork "iconv/$termuxPrefix/lib/libiconv.so"), (Join-Path $jreStage "lib/libiconv.so"))
    Invoke-Checked cp @("-L", (Join-Path $toolchain "sysroot/usr/lib/$triple/libc++_shared.so"), (Join-Path $jreStage "lib/libc++_shared.so"))
    Invoke-Checked cp @("-L", (Join-Path $jreWork "cacerts/$termuxPrefix/etc/tls/certs/java/cacerts"), (Join-Path $jreStage "lib/security/cacerts"))

    Invoke-Checked tar @("-chzf", $jreArchiveOut, "-C", $jreStage, ".")
    Write-Host "==> [$abi] Packed $jreArchiveOut"

    Get-ChildItem $abiJni | Select-Object Name, Length | Format-Table -AutoSize
}

Write-Host "==> Done! Native deps staged in: $outRoot"
Get-ChildItem (Join-Path $outRoot "assets") | Select-Object Name, Length | Format-Table -AutoSize
