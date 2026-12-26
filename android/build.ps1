[CmdletBinding()]
param([string] $Sdk = $env:ANDROID_HOME, [string] $Version = '35.0.1')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Join-Path $PSScriptRoot '..')
$toolsDir = (New-Item -ItemType Directory -Force -Path '.work\android-tools').FullName
$out = (New-Item -ItemType Directory -Force -Path '.work\android').FullName
$env:TEMP = $env:TMP = $out
$libs = (New-Item -ItemType Directory -Force -Path "$toolsDir\libs").FullName
$dist = (New-Item -ItemType Directory -Force -Path dist).FullName
if ($Sdk) {
    $platform = Join-Path $Sdk 'platforms\android-35\android.jar'
    $bt = Join-Path $Sdk "build-tools\$Version"
} else {
    $platform = "$toolsDir\platform\android-35\android.jar"
    $bt = "$toolsDir\build\android-15"
}
if (!(Test-Path -LiteralPath $platform) -or !(Test-Path -LiteralPath "$bt\aapt2.exe")) {
    throw 'Install Android platform 35 and Build Tools 35.0.1, then set ANDROID_HOME.'
}

function Invoke-BuildTool([string]$Tool, [string[]]$Arguments) {
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Tool failed ($LASTEXITCODE)" }
}
function Get-Jar([string]$Path, [string]$SHA256) {
    $file = Join-Path $libs ([IO.Path]::GetFileName($Path))
    if (!(Test-Path -LiteralPath $file)) {
        Invoke-BuildTool curl.exe @('-fsSL','--retry','2',"https://repo.maven.apache.org/maven2/$Path",'-o',"$file.part")
        Move-Item -LiteralPath "$file.part" -Destination $file
    }
    if ((Get-FileHash -LiteralPath $file).Hash -ne $SHA256) { throw "Checksum mismatch: $file" }
    return $file
}
$deps = @(
    Get-Jar 'org/java-websocket/Java-WebSocket/1.6.0/Java-WebSocket-1.6.0.jar' 'EAE29213E4F16515639C28957200F011B3967FFFCADA1962CF0255D24919C22F'
    Get-Jar 'org/slf4j/slf4j-api/2.0.13/slf4j-api-2.0.13.jar' 'E7C2A48E8515BA1F49FA637D57B4E2F590B3F5BD97407AC699C3AA5EFB1204A9'
    Get-Jar 'org/slf4j/slf4j-nop/2.0.13/slf4j-nop-2.0.13.jar' '8962A107B4A8BDF80B6C17E470CD3614AD3329643833FF5CF0C60C7DCE9DEAAC'
)

# Use a fresh staging directory, preventing old resources or classes from entering a new APK.
$stage = Join-Path $out ([guid]::NewGuid().ToString('N'))
foreach ($name in 'assets','java','classes','dex') {
    [void](New-Item -ItemType Directory -Force -Path (Join-Path $stage $name))
}
Copy-Item -LiteralPath LICENSE,'android\licenses\SLF4J.txt','android\licenses\Java-WebSocket.txt' -Destination "$stage\assets"
foreach ($file in 'index.html','viewer.css','gestures.js','viewer.js','files.js') {
    Copy-Item -LiteralPath "web\$file" -Destination "$stage\assets"
}
Invoke-BuildTool "$bt\aapt2.exe" @('compile','--dir','android\res','-o',"$stage\res.zip")
Invoke-BuildTool "$bt\aapt2.exe" @('link','-o',"$stage\app.apk",'-I',$platform,'--manifest','android\AndroidManifest.xml',
    '--java',"$stage\java",'-A',"$stage\assets","$stage\res.zip")
$sources = @(Get-ChildItem -LiteralPath 'android\src',"$stage\java" -Filter '*.java' -Recurse | Select-Object -ExpandProperty FullName)
Invoke-BuildTool javac.exe (@('-encoding','UTF-8','-source','8','-target','8','-Xlint:-options','-bootclasspath',
    "$platform;$bt\core-lambda-stubs.jar",'-classpath',($deps -join ';'),'-d',"$stage\classes") + $sources)
Invoke-BuildTool jar.exe @('cf',"$stage\classes.jar",'-C',"$stage\classes",'.')
Invoke-BuildTool java.exe (@('-cp',"$bt\lib\d8.jar",'com.android.tools.r8.D8','--min-api','26','--lib',$platform,
    '--output',"$stage\dex","$stage\classes.jar") + $deps)
Invoke-BuildTool jar.exe @('uf',"$stage\app.apk",'-C',"$stage\dex",'classes.dex')
Invoke-BuildTool "$bt\zipalign.exe" @('-f','4',"$stage\app.apk","$stage\aligned.apk")

# A local debug key is for development only. Explicit signing uses an external keystore.
$key = $env:LANGLASS_KEYSTORE
$alias = $env:LANGLASS_ALIAS
if (!$key) {
    $key = "$toolsDir\debug.p12"
    $alias = 'androiddebugkey'
    $env:LANGLASS_DEBUG_PASS = 'android'
    $pass = 'LANGLASS_DEBUG_PASS'
    if (!(Test-Path -LiteralPath $key)) {
        Invoke-BuildTool keytool.exe @('-genkeypair','-storetype','PKCS12','-keystore',$key,'-alias',$alias,
            '-storepass:env',$pass,'-keyalg','RSA','-keysize','2048','-validity','3650','-dname','CN=LanGlass Development')
    }
    $suffix = '-debug'
} else {
    if (!$alias -or !$env:LANGLASS_STORE_PASS) { throw 'Set LANGLASS_ALIAS and LANGLASS_STORE_PASS.' }
    $pass = 'LANGLASS_STORE_PASS'
    $suffix = ''
}
$ver = ([xml](Get-Content -Raw -LiteralPath android\AndroidManifest.xml)).manifest.versionName
$apk = Join-Path $dist "LanGlass-$ver$suffix.apk"
Invoke-BuildTool java.exe @('-jar',"$bt\lib\apksigner.jar",'sign','--ks',$key,'--ks-key-alias',$alias,
    '--ks-pass',"env:$pass",'--v4-signing-enabled','false','--out',$apk,"$stage\aligned.apk")
Invoke-BuildTool java.exe @('-jar',"$bt\lib\apksigner.jar",'verify','--verbose',$apk)
Get-Item -LiteralPath $apk | Select-Object FullName, Length
