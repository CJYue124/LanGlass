[CmdletBinding()]
param([string] $Dist, [switch] $Basic)
if (-not $Dist) { $Dist = Join-Path $PSScriptRoot '..\dist' }

# Run with Windows PowerShell 5.1. Both makecab and Windows Installer ship with Windows.
$ErrorActionPreference = 'Stop'
$productCode = '{67C35772-6C12-4502-8FF8-24C6532F6627}'
$upgradeCode = '{96D445B5-ACA4-4511-A433-4A507457EB4A}'
$componentCode = '{5CD716C5-C94A-4FEE-85E9-D747BDDE75B9}'
$app = Get-Item -LiteralPath (Join-Path $Dist 'LanGlass.exe')
$version = ([version]$app.VersionInfo.FileVersion).ToString(3)
$work = New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot '..\.work\packaging')
$msi = Join-Path $work.FullName "LanGlass-$version-Setup.msi"
$cab = Join-Path $work.FullName 'LanGlass.cab'
$files = @($app, (Get-Item -LiteralPath (Join-Path $Dist 'LICENSE.txt')),
                 (Get-Item -LiteralPath (Join-Path $Dist 'QRCoder.LICENSE.txt')))
if (-not $Basic) { $files += Get-Item -LiteralPath (Join-Path $Dist 'LanGlass.Video.dll') }
# CAB member names match the keys in the File table. Use relative paths so
# makecab can also run in a checkout with non-ASCII characters in its path.
foreach ($file in $files) { Copy-Item -LiteralPath $file.FullName -Destination $work.FullName -Force }
@(
    '.Set CabinetNameTemplate=LanGlass.cab'
    '.Set DiskDirectoryTemplate=.'
    '.Set CompressionType=LZX'
    '.Set Cabinet=ON'
    '.Set Compress=ON'
    $files.Name
) | Set-Content -LiteralPath (Join-Path $work.FullName 'files.ddf') -Encoding ASCII
Push-Location -LiteralPath $work.FullName
try {
    & "$env:SystemRoot\System32\makecab.exe" /F files.ddf | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "makecab failed ($LASTEXITCODE)" }
} finally { Pop-Location }

# Keep just the icon for Installed apps, avoiding a second copy of the complete EXE.
Add-Type -AssemblyName System.Drawing
$iconPath = Join-Path $work.FullName 'LanGlass.ico'
$icon = [Drawing.Icon]::ExtractAssociatedIcon($app.FullName)
$stream = [IO.File]::Create($iconPath)
try { $icon.Save($stream) }
finally { $stream.Dispose(); $icon.Dispose() }

function New-MsiTable([string] $Name, [string] $Definition) {
    $view = $db.OpenView(('CREATE TABLE `{0}` ({1})' -f $Name, $Definition))
    try { $view.Execute() }
    finally { [void] [Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) }
}

function Add-MsiRow([string] $Name, [object[]] $Fields) {
    $view = $db.OpenView(('SELECT * FROM `{0}`' -f $Name))
    $record = $installer.CreateRecord($Fields.Count)
    try {
        $view.Execute()
        for ($i = 1; $i -le $Fields.Count; $i++) {
            $value = $Fields[$i - 1]
            if ($null -eq $value) { continue }
            if ($value -is [IO.FileInfo]) { $record.SetStream($i, $value.FullName) }
            elseif ($value -is [int]) { $record.IntegerData($i) = $value }
            else { $record.StringData($i) = [string] $value }
        }
        $view.Modify(1, $record) # msiViewModifyInsert
    } finally {
        [void] [Runtime.InteropServices.Marshal]::FinalReleaseComObject($record)
        [void] [Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
    }
}

$installer = New-Object -ComObject WindowsInstaller.Installer
$db = $installer.OpenDatabase($msi, 3) # msiOpenDatabaseModeCreate
try {
    # Explicit Chinese code page keeps the title and shortcut intact on English build hosts.
    [IO.File]::WriteAllText((Join-Path $work.FullName 'codepage.idt'), "`r`n`r`n936`t_ForceCodepage`r`n", [Text.Encoding]::ASCII)
    $db.Import($work.FullName, 'codepage.idt')
    $summary = $db.SummaryInformation(20)
    $summary.Property(1) = 936
    $summary.Property(2) = 'Installation Database'
    $summary.Property(3) = '局域网投屏 (LanGlass)'
    $summary.Property(4) = 'LanGlass'
    $summary.Property(7) = 'x64;2052'
    $summary.Property(9) = [guid]::NewGuid().ToString('B').ToUpperInvariant()
    $summary.Property(14) = 500
    $summary.Property(15) = 10 # Compressed files, no elevation required
    $summary.Persist()
    [void] [Runtime.InteropServices.Marshal]::FinalReleaseComObject($summary)

    New-MsiTable Property '`Property` CHAR(72) NOT NULL, `Value` CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY `Property`'
    # ALLUSERS is intentionally absent. LIMITUI uses the built-in progress dialog.
    $properties = @{
        ProductName = '局域网投屏 (LanGlass)'
        ProductLanguage = '2052'
        ProductCode = $productCode
        ProductVersion = $version
        UpgradeCode = $upgradeCode
        Manufacturer = 'LanGlass'
        SecureCustomProperties = 'LANG_PREVIOUS'
        ARPPRODUCTICON = 'LanGlass.ico'
        ARPNOMODIFY = '1'
        LIMITUI = '1'
    }
    foreach ($pair in $properties.GetEnumerator()) { Add-MsiRow Property @($pair.Key, $pair.Value) }

    New-MsiTable Upgrade '`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(255), `Attributes` LONG NOT NULL, `Remove` CHAR(255), `ActionProperty` CHAR(72) NOT NULL PRIMARY KEY `UpgradeCode`, `VersionMin`, `VersionMax`, `Language`, `Attributes`'
    Add-MsiRow Upgrade @($upgradeCode, '0.1.0', $version, $null, 256, $null, 'LANG_PREVIOUS')
    New-MsiTable Directory '`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Directory`'
    Add-MsiRow Directory @('TARGETDIR', $null, 'SourceDir')
    Add-MsiRow Directory @('LocalAppDataFolder', 'TARGETDIR', '.')
    Add-MsiRow Directory @('UserProgramsFolder', 'LocalAppDataFolder', 'Programs')
    Add-MsiRow Directory @('INSTALLFOLDER', 'UserProgramsFolder', 'LanGlass')
    Add-MsiRow Directory @('ProgramMenuFolder', 'TARGETDIR', '.')

    New-MsiTable Feature '`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL PRIMARY KEY `Feature`'
    Add-MsiRow Feature @('Main', $null, '局域网投屏', $null, 1, 1, 'INSTALLFOLDER', 0)
    New-MsiTable FeatureComponents '`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Feature_`, `Component_`'
    Add-MsiRow FeatureComponents @('Main', 'Application')
    New-MsiTable Component '`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72) PRIMARY KEY `Component`'
    # 64-bit component with an HKCU key path for per-user installation.
    Add-MsiRow Component @('Application', $componentCode, 'INSTALLFOLDER', 260, $null, 'InstallPath')
    New-MsiTable Registry '`Registry` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, `Name` CHAR(255) LOCALIZABLE, `Value` CHAR(0) LOCALIZABLE, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Registry`'
    Add-MsiRow Registry @('InstallPath', 1, 'Software\LanGlass', 'InstallPath', '[INSTALLFOLDER]', 'Application')
    # Reuse the selected directory on maintenance and uninstall, even if the caller
    # originally supplied INSTALLFOLDER on the command line.
    # AppSearch requires the Signature table. An absent row denotes a directory.
    New-MsiTable Signature '`Signature` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL, `MinVersion` CHAR(20), `MaxVersion` CHAR(20), `MinSize` LONG, `MaxSize` LONG, `MinDate` LONG, `MaxDate` LONG, `Languages` CHAR(255) PRIMARY KEY `Signature`'
    New-MsiTable RegLocator '`Signature_` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL, `Name` CHAR(255), `Type` SHORT PRIMARY KEY `Signature_`'
    Add-MsiRow RegLocator @('PreviousFolder', 1, 'Software\LanGlass', 'InstallPath', 16)
    New-MsiTable AppSearch '`Property` CHAR(72) NOT NULL, `Signature_` CHAR(72) NOT NULL PRIMARY KEY `Property`, `Signature_`'
    Add-MsiRow AppSearch @('INSTALLFOLDER', 'PreviousFolder')

    New-MsiTable File '`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `FileSize` LONG NOT NULL, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` SHORT NOT NULL PRIMARY KEY `File`'
    Add-MsiRow File @('LanGlass.exe', 'Application', 'LanGlass.exe', [int] $app.Length, $installer.FileVersion($app.FullName), $null, 512, 1)
    Add-MsiRow File @('LICENSE.txt', 'Application', 'LICENSE.txt', [int] $files[1].Length, $null, $null, 512, 2)
    Add-MsiRow File @('QRCoder.LICENSE.txt', 'Application', 'QRCODER.TXT|QRCoder.LICENSE.txt', [int] $files[2].Length, $null, $null, 512, 3)
    if (-not $Basic) {
        Add-MsiRow File @('LanGlass.Video.dll', 'Application', 'LGVIDEO.DLL|LanGlass.Video.dll', [int] $files[3].Length, $null, $null, 512, 4)
    }
    New-MsiTable Media '`DiskId` SHORT NOT NULL, `LastSequence` SHORT NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`'
    Add-MsiRow Media @(1, [int] $files.Count, $null, '#LanGlass.cab', $null, $null)
    Add-MsiRow _Streams @('LanGlass.cab', (Get-Item -LiteralPath $cab))
    New-MsiTable Icon '`Name` CHAR(72) NOT NULL, `Data` OBJECT NOT NULL PRIMARY KEY `Name`'
    Add-MsiRow Icon @('LanGlass.ico', (Get-Item -LiteralPath $iconPath))
    New-MsiTable Shortcut '`Shortcut` CHAR(72) NOT NULL, `Directory_` CHAR(72) NOT NULL, `Name` CHAR(128) NOT NULL LOCALIZABLE, `Component_` CHAR(72) NOT NULL, `Target` CHAR(72) NOT NULL, `Arguments` CHAR(255), `Description` CHAR(255) LOCALIZABLE, `Hotkey` SHORT, `Icon_` CHAR(72), `IconIndex` SHORT, `ShowCmd` SHORT, `WkDir` CHAR(72) PRIMARY KEY `Shortcut`'
    Add-MsiRow Shortcut @('StartMenu', 'ProgramMenuFolder', 'LanGlass|局域网投屏', 'Application', '[#LanGlass.exe]', $null, '连接 Android 和 Windows，双向投屏或传输文件', $null, $null, $null, 1, 'INSTALLFOLDER')

    New-MsiTable InstallExecuteSequence '`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`'
    $sequence = @(
        'FindRelatedProducts', 'AppSearch', 'CostInitialize', 'FileCost', 'CostFinalize', 'InstallValidate',
        'InstallInitialize', 'RemoveExistingProducts',
        'ProcessComponents', 'UnpublishFeatures', 'RemoveRegistryValues', 'RemoveShortcuts',
        'RemoveFiles', 'InstallFiles', 'CreateShortcuts', 'WriteRegistryValues', 'RegisterUser',
        'RegisterProduct', 'PublishFeatures', 'PublishProduct', 'InstallFinalize'
    )
    for ($i = 0; $i -lt $sequence.Count; $i++) {
        $condition = if ($sequence[$i] -eq 'AppSearch') { 'Installed OR LANG_PREVIOUS' } else { $null }
        Add-MsiRow InstallExecuteSequence @($sequence[$i], $condition, ($i + 1))
    }
    $db.Commit()
} finally {
    [void] [Runtime.InteropServices.Marshal]::FinalReleaseComObject($db)
    [void] [Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
}
Copy-Item -LiteralPath $msi -Destination $app.DirectoryName -Force
