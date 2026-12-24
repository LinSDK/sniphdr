# Builds a SnipHDR release: native AVIF libraries (if not built yet), tests, the self-contained app and the
# native-code Win+Shift+S handler, then the installer, written to <OutputDir>\SnipHDR-<version>-Setup.exe.
# OutputDir defaults to a Releases folder next to the repository (outside it: installers aren't kept in git).
# Needs: .NET 10 SDK, Visual Studio 2022 Build Tools (C++ and vcpkg), Inno Setup 6.
param([switch]$SkipTests, [string]$OutputDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot   # the repository
$releases = if ($OutputDir) { $OutputDir } else { Join-Path (Split-Path $root) 'Releases' }
New-Item -ItemType Directory -Force $releases | Out-Null
$publish = Join-Path $PSScriptRoot 'publish'
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version

# Native AOT (the handler) and vcvars find Visual Studio with vswhere.exe, which isn't on PATH by default.
$vsInstaller = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
if ((Test-Path "$vsInstaller\vswhere.exe") -and ($env:PATH -notlike "*$vsInstaller*")) { $env:PATH = "$vsInstaller;$env:PATH" }

function Invoke-Step([string]$name, [scriptblock]$step) {
    Write-Host "== $name" -ForegroundColor Cyan
    & $step
    if ($LASTEXITCODE -ne 0) { throw "$name failed ($LASTEXITCODE)" }
}

if (-not (Test-Path (Join-Path $root 'native\bin\sniphdr_avif.dll'))) {
    Invoke-Step 'native libraries (libavif, libaom)' { & (Join-Path $root 'native\build.ps1') }
}

if (-not $SkipTests) {
    Invoke-Step 'tests' { dotnet test (Join-Path $root 'tests\SnipHdr.Core.Tests') -c Release -nologo -v q }
    # Capture and overlay, on this PC's graphics card. Nothing appears on screen.
    Invoke-Step 'capture and overlay tests' { dotnet test (Join-Path $root 'tests\SnipHdr.App.Tests') -c Release -nologo -v q }
}

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
# The .NET runtime shipped inside SnipHDR (self-contained app, Native AOT handler). 10.0.14 fixes CVE-2026-111497
# (Brotli decoder; SnipHDR never decompresses Brotli, but the release shouldn't carry it). Raise with each patch.
$runtime = '10.0.14'
# Self-contained: users don't need to install .NET.
Invoke-Step 'publish app' { dotnet publish (Join-Path $root 'src\SnipHdr.App') -c Release -r win-x64 --self-contained -p:PatchedRuntimeVersion=$runtime -p:DebugType=none -nologo -v q -o $publish }
Invoke-Step 'publish handler' { dotnet publish (Join-Path $root 'src\SnipHdr.Handler') -c Release -p:PatchedRuntimeVersion=$runtime -p:DebugType=none -nologo -v q -o $publish }
Invoke-Step 'publish key helper' { dotnet publish (Join-Path $root 'src\SnipHdr.Keys') -c Release -p:PatchedRuntimeVersion=$runtime -p:DebugType=none -nologo -v q -o $publish }
$shipped = (Get-Item (Join-Path $publish 'coreclr.dll')).VersionInfo.ProductVersion
Write-Host "runtime in the app: $shipped"

# Third-party notices the bundled code requires: the AVIF libraries' (from native\build.ps1) and .NET's.
$licenses = Join-Path $publish 'licenses'
if (-not (Test-Path (Join-Path $root 'native\bin\licenses\libavif.txt'))) { throw 'native\bin\licenses is missing: delete native\bin and rebuild' }
Copy-Item (Join-Path $root 'native\bin\licenses') $licenses -Recurse -Force
$dotnet = Split-Path (Get-Command dotnet).Source
Copy-Item (Join-Path $dotnet 'LICENSE.txt') (Join-Path $licenses 'dotnet.txt')
Copy-Item (Join-Path $dotnet 'ThirdPartyNotices.txt') (Join-Path $licenses 'dotnet-third-party-notices.txt')

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup)' }
New-Item -ItemType Directory -Force $releases | Out-Null
Invoke-Step 'installer' { & $iscc /Q "/DAppVersion=$version" "/DPublishDir=$publish" "/DOutputDir=$releases" (Join-Path $PSScriptRoot 'SnipHDR.iss') }

Get-Item (Join-Path $releases "SnipHDR-$version-Setup.exe") | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
