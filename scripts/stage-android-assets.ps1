#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Packages Solace staticdata, WebPortal published wwwroot + endpoints manifest,
    AuthServer wwwroot, and public_suffix_list.dat into src/Solace.Mobile.Android/NativeDeps/assets/
    so Solace.Mobile.Android bundles them into the APK.
#>
param(
    [string]$Version = "",
    [string]$InformationalVersion = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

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

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$assetsDir = Join-Path $repoRoot "src/Solace.Mobile.Android/NativeDeps/assets"
$workDir = Join-Path $repoRoot ".android-deps-build/webportal-publish"

New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null

Write-Host "==> Packing clean git-tracked staticdata.tar.gz..."
Invoke-Checked git @("-C", (Join-Path $repoRoot "staticdata"), "archive", "--format=tar.gz", "HEAD", "-o", (Join-Path $assetsDir "staticdata.tar.gz"))

Write-Host "==> Publishing Solace.WebPortal static web assets..."
if (Test-Path $workDir) {
    Remove-Item -Recurse -Force $workDir
}
$publishArgs = @(
    "publish",
    (Join-Path $repoRoot "src/Solace.WebPortal/Solace.WebPortal.csproj"),
    "-c", "Release",
    "-p:EFScaffoldModelStage=none",
    "-p:EFPrecompileQueriesStage=none",
    "-p:CompressionEnabled=false",
    "-o", $workDir,
    "--nologo",
    "-v:minimal"
)
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $publishArgs += "/p:Version=$Version"
}
if (-not [string]::IsNullOrWhiteSpace($InformationalVersion)) {
    $publishArgs += "/p:InformationalVersion=$InformationalVersion"
}
Invoke-Checked dotnet $publishArgs
Invoke-Checked tar @("-I", "gzip -9", "-cf", (Join-Path $assetsDir "webportal-wwwroot.tar.gz"), "-C", (Join-Path $workDir "wwwroot"), ".")
Copy-Item (Join-Path $workDir "Solace.WebPortal.staticwebassets.endpoints.json") (Join-Path $assetsDir "Solace.WebPortal.staticwebassets.endpoints.json") -Force

Write-Host "==> Packing AuthServer wwwroot and public_suffix_list.dat..."
Invoke-Checked tar @("-I", "gzip -9", "-cf", (Join-Path $assetsDir "auth-wwwroot.tar.gz"), "-C", (Join-Path $repoRoot "src/Solace.AuthServer/wwwroot"), ".")
Copy-Item (Join-Path $repoRoot "src/Solace.AuthServer/public_suffix_list.dat") (Join-Path $assetsDir "public_suffix_list.dat") -Force

Write-Host "==> Staged Android assets:"
Get-ChildItem $assetsDir | Select-Object Name, Length | Format-Table -AutoSize
