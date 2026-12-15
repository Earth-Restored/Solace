#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Maps a SemVer release tag (e.g. v1.0.0-alpha.1, v1.0.0-beta.2, v1.0.0-rc.1, v1.0.0)
    to a strictly monotonic 32-bit Android versionCode (ApplicationVersion).

    Formula:
      Major * 10_000_000 + Minor * 100_000 + Patch * 1_000 + PreReleaseOffset

    PreReleaseOffset:
      dev / other prerelease : 1..99
      alpha.N                : 100 + N (1..199)
      beta.N                 : 300 + N (1..199)
      rc.N                   : 500 + N (1..199)
      stable (no prerelease) : 999
#>
param(
    [Parameter(Mandatory)]
    [string]$Version
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$trimmed = $Version.Trim().TrimStart('v', 'V')
$semVerMatch = [regex]::Match($trimmed, '^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?:-(?<pre>[0-9A-Za-z.\-]+))?(?:\+.*)?$')

if (-not $semVerMatch.Success) {
    Write-Output 1
    exit 0
}

$major = [int]::Parse($semVerMatch.Groups['major'].Value, [System.Globalization.CultureInfo]::InvariantCulture)
$minor = [int]::Parse($semVerMatch.Groups['minor'].Value, [System.Globalization.CultureInfo]::InvariantCulture)
$patch = [int]::Parse($semVerMatch.Groups['patch'].Value, [System.Globalization.CultureInfo]::InvariantCulture)
$pre = $semVerMatch.Groups['pre'].Value

$preOffset = 999
if (-not [string]::IsNullOrEmpty($pre)) {
    $preMatch = [regex]::Match($pre, '^(?<label>[A-Za-z]+)[\.\-]?(?<num>\d+)?')
    $label = if ($preMatch.Success) { $preMatch.Groups['label'].Value.ToLowerInvariant() } else { $pre.ToLowerInvariant() }
    $parsedNum = 1
    if ($preMatch.Success -and [int]::TryParse($preMatch.Groups['num'].Value, [System.Globalization.NumberStyles]::Integer, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$parsedNum)) {
        $parsedNum = [int]::Clamp($parsedNum, 1, 199)
    } else {
        $parsedNum = 1
    }

    $preOffset = switch ($label) {
        "alpha" { 100 + $parsedNum }
        "beta"  { 300 + $parsedNum }
        "rc"    { 500 + $parsedNum }
        default { [int]::Clamp($parsedNum, 1, 99) }
    }
}

$versionCode = ($major * 10000000) + ($minor * 100000) + ($patch * 1000) + $preOffset
Write-Output $versionCode
