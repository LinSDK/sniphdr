# Builds libavif (with libaom) from the official sources via vcpkg, release only, then SnipHDR's shim
# (sniphdr_avif.dll), and copies all the DLLs to native\bin.
# ports\libavif is vcpkg's libavif recipe plus a libjpeg-turbo dependency: its pkg-config file names libjpeg,
# which this libyuv no longer pulls in, so the stock recipe fails its own check.
$ErrorActionPreference = 'Stop'
$tools = 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC'
$vcpkg = "$tools\vcpkg\vcpkg.exe"
Push-Location $PSScriptRoot  # vcpkg reads vcpkg.json from the current folder
& $vcpkg install --triplet x64-windows-release --x-install-root "$PSScriptRoot\installed"
if ($LASTEXITCODE -ne 0) { throw "vcpkg failed ($LASTEXITCODE)" }

$root = "$PSScriptRoot\installed\x64-windows-release"
$bin = "$PSScriptRoot\bin"
$obj = "$PSScriptRoot\obj"
New-Item -ItemType Directory -Force $bin, $obj | Out-Null

# The shim: one C file against libavif's import library.
$compile = "`"$tools\Auxiliary\Build\vcvars64.bat`" >nul && cl /nologo /O2 /W3 /LD /DAVIF_DLL " +
    "/I`"$root\include`" `"$PSScriptRoot\sniphdr_avif.c`" /Fo`"$obj\\`" /Fe`"$bin\sniphdr_avif.dll`" " +
    "/link `"$root\lib\avif.lib`""
cmd /c $compile
if ($LASTEXITCODE -ne 0) { throw "shim compile failed ($LASTEXITCODE)" }
Remove-Item "$bin\sniphdr_avif.lib", "$bin\sniphdr_avif.exp" -ErrorAction SilentlyContinue

# Only what sniphdr_avif.dll needs at run time: libavif, aom, libyuv (and libjpeg if libyuv pulls it in).
Copy-Item "$root\bin\*.dll" $bin -Force

# Their licenses must travel with the DLLs: vcpkg keeps each port's copyright notice in share\<port>\copyright.
New-Item -ItemType Directory -Force "$bin\licenses" | Out-Null
foreach ($port in 'libavif', 'aom', 'libyuv', 'libjpeg-turbo') {
    Copy-Item "$root\share\$port\copyright" "$bin\licenses\$port.txt" -Force
}
Get-ChildItem $bin -Recurse -File | Select-Object Name, Length
Pop-Location
