# Exercise a real per-user install. Only launch on explicit request (new firewall path).
param([switch] $Launch)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Join-Path $PSScriptRoot '..')
$version = ([version](Get-Item -LiteralPath dist/LanGlass.exe).VersionInfo.FileVersion).ToString(3)
$package = (Resolve-Path -LiteralPath "dist\LanGlass-$version-Setup.msi").Path
$work = (Resolve-Path -LiteralPath '.work').Path
$target = Join-Path $work 'installed'
$program = Join-Path $target 'LanGlass.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) '局域网投屏.lnk'
$key = 'HKCU:\Software\LanGlass'
$product = '{A133CE99-32A9-4C5E-86DD-F0C8E93248BD}'
$installer = New-Object -ComObject WindowsInstaller.Installer
if (($installer.ProductState($product) -ne -1) -or (Test-Path -LiteralPath $key) -or
    (Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $program)) {
    throw 'Existing install or shortcut detected. Test cancelled.'
}

function Invoke-MsiTest([string]$Mode, [string]$Options, [string]$Log) {
    $arguments = "$Mode ""$package"" $Options /qn /norestart /L*v ""$work\$Log.log"""
    $result = Start-Process -FilePath msiexec.exe -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
    if ($result.ExitCode -ne 0) { throw "MSI error $($result.ExitCode) ($Log.log)" }
}

Invoke-MsiTest '/i' "INSTALLFOLDER=""$target""" 'install'
try {
    foreach ($file in 'LanGlass.exe','LICENSE.txt','QRCoder.LICENSE.txt') {
        if ((Get-FileHash -LiteralPath (Join-Path $target $file)).Hash -ne (Get-FileHash -LiteralPath (Join-Path 'dist' $file)).Hash) {
            throw "Installed file differs from portable one: $file"
        }
    }
    if (-not (Test-Path -LiteralPath $shortcut)) { throw 'Start Menu shortcut is missing' }
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($shortcut)
    if ($link.TargetPath -ne $program) { throw "Unexpected link: $($link.TargetPath)" }
    Write-Output 'Install, EXE hash and Start Menu shortcut OK'
    if ($Launch) {
        & python -X utf8 tests/desktop.py $link.TargetPath
        if ($LASTEXITCODE -ne 0) { throw 'Installed app failed to start' }
    }
} finally {
    Invoke-MsiTest '/x' '' 'uninstall'
}
if ((Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $shortcut) -or
    (Test-Path -LiteralPath (Join-Path $target 'LICENSE.txt')) -or (Test-Path -LiteralPath (Join-Path $target 'QRCoder.LICENSE.txt')) -or
    (Get-ItemProperty -Path $key -Name InstallPath -ErrorAction SilentlyContinue) -or
    ($installer.ProductState($product) -ne -1)) { throw 'Uninstall incomplete' }
Write-Output 'Uninstall and removal of file, shortcut and registration OK'
