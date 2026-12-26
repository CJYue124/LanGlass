# Build the optional x64 Windows video helper. Uses system graphics APIs only.
[CmdletBinding()]
param([string] $Output = 'dist')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Join-Path $PSScriptRoot '..')
$work = (New-Item -ItemType Directory -Force -Path .work\native).FullName
$bin = (New-Item -ItemType Directory -Force -Path $Output).FullName
$env:TEMP = $env:TMP = $work

$vs = $env:VSINSTALLDIR
if (!$vs) {
    $where = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (!(Test-Path -LiteralPath $where)) { throw 'Install Visual Studio C++ Build Tools or use -Basic.' }
    $vs = & $where -nologo -latest -products '*' -prerelease -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
if (!$vs) { throw 'Visual Studio C++ x64 tools not found. Install them or use -Basic.' }
$ver = (Get-Content -LiteralPath "$vs\VC\Auxiliary\Build\Microsoft.VCToolsVersion.default.txt" -Raw).Trim()
$vc = "$vs\VC\Tools\MSVC\$ver"
$tools = "$vc\bin\Hostx64\x64"
$kit = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$sdk = Get-ChildItem -Directory "$kit\Include" | Where-Object {
    $_.Name -match '^10\.\d+\.\d+\.\d+$' -and (Test-Path "$kit\bin\$($_.Name)\x64\fxc.exe")
} | Sort-Object { [version]$_.Name } -Descending | Select-Object -ExpandProperty Name -First 1
if (!$sdk) { throw 'A Windows SDK with fxc.exe is required for GPU scaling.' }
$inc = "$kit\Include\$sdk"
$env:INCLUDE = "$vc\include;$inc\shared;$inc\um;$inc\ucrt;$inc\winrt;$work"
$env:LIB = "$vc\lib\x64;$kit\Lib\$sdk\um\x64;$kit\Lib\$sdk\ucrt\x64"
$env:Path = "$tools;$env:Path"
foreach ($shader in @('Triangle','Reduce')) {
    $target,$name = if ($shader -eq 'Triangle') { 'vs_4_0','lgVertex' } else { 'ps_4_0','lgPixel' }
    & "$kit\bin\$sdk\x64\fxc.exe" /nologo /O3 /Qstrip_debug /Qstrip_reflect /E $shader /T $target /Fh "$work\$shader.h" /Vn $name native\Scale.hlsl
    if ($LASTEXITCODE) { throw 'Shader build failed' }
}
& "$tools\cl.exe" /nologo /O2 /MT /GL /W4 /EHsc /utf-8 /std:c++17 /LD /DUNICODE /D_UNICODE /DNOMINMAX /Fo"$work\\" native\Desktop.cpp native\Avc.cpp `
    /link /OUT:"$bin\LanGlass.Video.dll" /IMPLIB:"$work\Video.lib" /OPT:REF /OPT:ICF /LTCG /DYNAMICBASE /NXCOMPAT d3d11.lib dxgi.lib user32.lib ole32.lib mfplat.lib mfuuid.lib wmcodecdspuuid.lib strmiids.lib
if ($LASTEXITCODE) { throw 'Native build failed' }
Get-Item -LiteralPath "$bin\LanGlass.Video.dll" | Select-Object Name,Length
