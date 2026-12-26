$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Join-Path $PSScriptRoot '..')
$work = (New-Item -ItemType Directory -Force -Path .work).FullName
$env:TMP = $env:TEMP = $work
$compiler = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $compiler /nologo /codepage:65001 /platform:x64 /optimize+ /out:.work\SessionChecks.exe tests\SessionChecks.cs /reference:System.Security.dll src\LanIdentity.cs src\LocalServer.cs src\Pairing.cs src\FileLink.cs src\DesktopInput.cs src\DesktopCapture.cs src\PhoneScreen.cs src\AvcDecoder.cs
if ($LASTEXITCODE -ne 0) {throw 'Compilation failed'}
& .\.work\SessionChecks.exe
if ($LASTEXITCODE -ne 0) {throw 'Session checks failed'}
