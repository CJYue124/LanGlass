[CmdletBinding()]
param([switch] $PortableOnly, [switch] $Basic, [switch] $InstallerOnly)
if ($PortableOnly -and $InstallerOnly) { throw 'Choose either -InstallerOnly or -PortableOnly' }
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$work = New-Item -ItemType Directory -Force -Path .work
$dist = New-Item -ItemType Directory -Force -Path dist
$env:TEMP = $env:TMP = $work.FullName
$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Pin and verify the only runtime dependency. Build again offline from the cache.
$package = Join-Path $work.FullName 'qrcoder.1.10.0.zip'
if (-not (Test-Path -LiteralPath $package)) {
    $url = 'https://api.nuget.org/v3-flatcontainer/qrcoder/1.10.0/qrcoder.1.10.0.nupkg'
    & curl.exe -fsSL --retry 2 --connect-timeout 20 $url -o "$package.part"
    if ($LASTEXITCODE -ne 0) { throw 'Could not download QRCoder' }
    Move-Item -LiteralPath "$package.part" -Destination $package
}
if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne '83F6EEAA4151FD990C8187B0797341BCEE00A598A9D41940FCA4CFD69D5C6254') {
    throw "QRCoder package checksum mismatch: $package"
}
$archive = [IO.Compression.ZipFile]::OpenRead($package)
try {
    foreach ($entry in 'lib/net40/QRCoder.dll','LICENSE.txt') {
        $path = Join-Path $work.FullName ([IO.Path]::GetFileName($entry))
        [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($entry), $path, $true)
    }
} finally { $archive.Dispose() }

$defines = @()
if ($Basic) { $defines += '/define:BASIC' }
else {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\native\build.ps1
    if ($LASTEXITCODE -ne 0) { throw 'Video module build failed' }
}
& $compiler @defines /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /warn:4 /win32icon:src/LanGlass.ico `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Security.dll /reference:.work/QRCoder.dll `
    /resource:.work/QRCoder.dll,QRCoder.dll /resource:.work/LICENSE.txt,QRCoder.LICENSE.txt /resource:LICENSE,LICENSE.txt `
    /resource:web/index.html,index.html /resource:web/viewer.css,viewer.css /resource:web/viewer.js,viewer.js /resource:web/gestures.js,gestures.js /resource:web/files.js,files.js `
    /out:dist/LanGlass.exe src\*.cs
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
Copy-Item -LiteralPath .work/LICENSE.txt -Destination dist/QRCoder.LICENSE.txt -Force
Copy-Item -LiteralPath LICENSE -Destination dist/LICENSE.txt -Force
$version = ([version](Get-Item -LiteralPath dist/LanGlass.exe).VersionInfo.FileVersion).ToString(3)
$portable = "dist/LanGlass-$version-Portable.zip"
$files = @('dist/LanGlass.exe','dist/QRCoder.LICENSE.txt','dist/LICENSE.txt')
if (-not $Basic) { $files += 'dist/LanGlass.Video.dll' }
$packages = @()
if (-not $InstallerOnly) {
    Compress-Archive -LiteralPath $files -DestinationPath $portable -Force
    $packages += $portable
}
if (-not $PortableOnly) {
    $options = @()
    if ($Basic) { $options += '-Basic' }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\packaging\Build-Installer.ps1 @options
    if ($LASTEXITCODE -ne 0) { throw 'MSI build failed' }
    $packages += "dist/LanGlass-$version-Setup.msi"
}
$sums = foreach ($file in $packages) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    $hash + '  ' + [IO.Path]::GetFileName($file)
}
$sums | Set-Content -Encoding ascii -LiteralPath dist/SHA256SUMS.txt
Get-ChildItem -LiteralPath $dist.FullName | Select-Object Name,Length
