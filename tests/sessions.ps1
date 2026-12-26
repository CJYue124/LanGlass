param([switch] $Video, [switch] $Discovery)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Join-Path $PSScriptRoot '..')
$work = (New-Item -ItemType Directory -Force -Path .work).FullName
$env:TMP = $env:TEMP = $work
$compiler = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $compiler /nologo /codepage:65001 /platform:x64 /optimize+ /out:.work\SessionChecks.exe tests\SessionChecks.cs /reference:System.Security.dll src\LanIdentity.cs src\Discovery.cs src\Preferences.cs src\LocalServer.cs src\Pairing.cs src\FileLink.cs src\DesktopInput.cs src\DesktopCapture.cs src\PhoneScreen.cs src\AvcDecoder.cs src\AvcEncoder.cs
if ($LASTEXITCODE -ne 0) {throw 'Compilation failed'}
$options = @()
if ($Discovery) { $options += '-Discovery' }
& .\.work\SessionChecks.exe @options
if ($LASTEXITCODE -ne 0) {throw 'Session checks failed'}
if ($Video) {
    Copy-Item -LiteralPath dist\LanGlass.Video.dll -Destination $work -Force
    & $compiler /nologo /codepage:65001 /platform:x64 /optimize+ /main:VideoChecks /out:.work\VideoChecks.exe /reference:System.Security.dll /reference:.work\QRCoder.dll tests\VideoChecks.cs src\*.cs
    if ($LASTEXITCODE -ne 0) {throw 'Codec check compilation failed'}
    & .\.work\VideoChecks.exe
    if ($LASTEXITCODE -ne 0) {throw 'Codec checks failed'}
}
