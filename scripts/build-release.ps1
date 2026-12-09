<#
.SYNOPSIS
    Builds, tests, publishes standalone win-x64, removes old installers in dist/, and compiles the latest Inno Setup EXE.
#>
param(
    [switch]$SkipRestore
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $SkipRestore) {
    dotnet restore GamingVpnOptimizer.sln --configfile nuget.config -r win-x64
}

dotnet test tests\GamingVpnOptimizer.Tests\GamingVpnOptimizer.Tests.csproj -c Release --no-restore
dotnet publish src\GamingVpnOptimizer.App\GamingVpnOptimizer.App.csproj -c Release -r win-x64 --self-contained true --no-restore -o publish\win-x64

# Automatically remove all older installer versions in dist/ before building the new release
$distDir = Join-Path $root 'dist'
if (Test-Path $distDir) {
    Get-ChildItem $distDir -Filter 'GamingVpnOptimizer-Setup-*.exe' | ForEach-Object {
        Write-Host "Removing old installer: $($_.Name)"
        Remove-Item $_.FullName -Force
    }
}

$isccCandidates = @(
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe',
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw 'Inno Setup 6 (ISCC.exe) not found.'
}

& $iscc (Join-Path $root 'installer\GamingVpnOptimizer.iss')
Get-ChildItem $distDir -Filter 'GamingVpnOptimizer-Setup-*.exe' | Format-Table Name, Length, LastWriteTime -AutoSize

