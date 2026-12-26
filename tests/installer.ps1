# Exercise a real per-user install. Only launch on explicit request (new firewall path).
param([switch] $Launch, [switch] $Upgrade, [switch] $Basic,
      [ValidateSet('0.1.0','0.4.0','0.5.0')] [string] $From = '0.5.0')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Join-Path $PSScriptRoot '..')
$version = ([version](Get-Item -LiteralPath dist/LanGlass.exe).VersionInfo.FileVersion).ToString(3)
$package = (Resolve-Path -LiteralPath "dist\LanGlass-$version-Setup.msi").Path
$work = (Resolve-Path -LiteralPath '.work').Path
$target = Join-Path $work 'installed'
$program = Join-Path $target 'LanGlass.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) '局域网投屏.lnk'
$key = 'HKCU:\Software\LanGlass'
$product = '{67C35772-6C12-4502-8FF8-24C6532F6627}'
$from050 = '{2CE175CF-EC57-452D-99F0-0DB1A68A2F04}'
$previous = '{A133CE99-32A9-4C5E-86DD-F0C8E93248BD}'
$oldProduct = '{87C57AE6-D96F-4E64-B645-A14C771EB11A}'
$oldShortcut = Join-Path ([Environment]::GetFolderPath('Programs')) '映窗.lnk'
$installer = New-Object -ComObject WindowsInstaller.Installer
if (($installer.ProductState($from050) -ne -1) -or ($installer.ProductState($product) -ne -1) -or ($installer.ProductState($oldProduct) -ne -1) -or
    ($installer.ProductState($previous) -ne -1) -or (Test-Path -LiteralPath (Join-Path $target 'LanGlass.Video.dll')) -or
    (Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $oldShortcut) -or
    (Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $program)) {
    throw 'Existing install or shortcut detected. Test cancelled.'
}

function Invoke-MsiTest([string]$Mode, [string]$Options, [string]$Log, [string]$Path = $package) {
    $arguments = "$Mode ""$Path"" $Options /qn /norestart /L*v ""$work\$Log.log"""
    $result = Start-Process -FilePath msiexec.exe -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
    if ($result.ExitCode -ne 0) { throw "MSI error $($result.ExitCode) ($Log.log)" }
}

if ($Upgrade) {
    $checksums = @{
        '0.1.0' = '4AA82892C9A248B7E8471AA63644AEDF2F1DF8086A0A644AEA0B477797C68592'
        '0.5.0' = 'BC47237B8632FA83DB311E70BDC7E85D394A6F44C6214933A7E4671992B20073'
        '0.4.0' = 'D6E5886ECCA7C875121A554FE7C9340A2534E92E113A35E87687A282566363FD'
    }
    $original = (Resolve-Path -LiteralPath "dist\LanGlass-$From-Setup.msi").Path
    if ((Get-FileHash -LiteralPath $original).Hash -ne $checksums[$From]) {
        throw "Use the original $From MSI from GitHub Releases."
    }
    Invoke-MsiTest '/i' "INSTALLFOLDER=""$target""" 'install-before-upgrade' $original
}
try {
    Invoke-MsiTest '/i' "INSTALLFOLDER=""$target""" 'install'
    if (($installer.ProductState($from050) -ne -1) -or ($installer.ProductState($oldProduct) -ne -1) -or ($installer.ProductState($previous) -ne -1) -or
        (Test-Path -LiteralPath $oldShortcut)) {
        throw 'Upgrade left a previous registration or shortcut'
    }
    $files = @('LanGlass.exe','LICENSE.txt','QRCoder.LICENSE.txt')
    if (-not $Basic) { $files += 'LanGlass.Video.dll' }
    foreach ($file in $files) {
        if ((Get-FileHash -LiteralPath (Join-Path $target $file)).Hash -ne (Get-FileHash -LiteralPath (Join-Path 'dist' $file)).Hash) {
            throw "Installed file differs from build output: $file"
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
    if ($installer.ProductState($product) -ne -1) { Invoke-MsiTest '/x' '' 'uninstall' }
    if ($Upgrade -and ($installer.ProductState($from050) -ne -1 -or $installer.ProductState($oldProduct) -ne -1 -or $installer.ProductState($previous) -ne -1)) {
        Invoke-MsiTest '/x' '' 'uninstall-original' $original
    }
}
if ((Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $shortcut) -or
    (Test-Path -LiteralPath (Join-Path $target 'LanGlass.Video.dll')) -or
    (Test-Path -LiteralPath (Join-Path $target 'LICENSE.txt')) -or (Test-Path -LiteralPath (Join-Path $target 'QRCoder.LICENSE.txt')) -or
    (Get-ItemProperty -Path $key -Name InstallPath -ErrorAction SilentlyContinue) -or
    ($installer.ProductState($product) -ne -1)) { throw 'Uninstall incomplete' }
Write-Output 'Uninstall and removal of file, shortcut and registration OK'
