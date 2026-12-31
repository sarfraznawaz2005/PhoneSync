# Builds and signs PhoneSync.apk without Gradle.
# Uses only the Android SDK (aapt2, d8, zipalign, apksigner) and the JDK (javac, jar, keytool).
# First run creates a signing key in mobile\signing\. Keep that folder: the same key is needed
# so a new APK installs over the old one.
param([switch]$Install, [string]$OutDir)

$ErrorActionPreference = 'Stop'
$root   = Split-Path -Parent $MyInvocation.MyCommand.Path
$mobile = Join-Path $root 'mobile'
$build  = Join-Path $mobile 'build'
$dist   = if ($OutDir) { $OutDir } else { Join-Path $root 'dist' }
$sign   = Join-Path $mobile 'signing'

function Step($m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Run($exe, [string[]]$argv) {
    & $exe @argv
    if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($exe)) failed (exit $LASTEXITCODE)" }
}

# ---- find tools ----
$sdk = $env:ANDROID_HOME
if (-not $sdk) { $sdk = $env:ANDROID_SDK_ROOT }
if (-not $sdk) { $sdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk' }
if (-not (Test-Path $sdk)) { throw "Android SDK not found. Set ANDROID_HOME." }

$bt = Get-ChildItem (Join-Path $sdk 'build-tools') -Directory |
      Where-Object { Test-Path (Join-Path $_.FullName 'd8.bat') } |
      Sort-Object { [version]($_.Name -replace '[^0-9.]', '') } -Descending | Select-Object -First 1
if (-not $bt) { throw "No build-tools with d8 found in $sdk\build-tools" }
$plat = Get-ChildItem (Join-Path $sdk 'platforms') -Directory |
        Where-Object { Test-Path (Join-Path $_.FullName 'android.jar') } |
        Sort-Object { [int](($_.Name -replace '[^0-9]', '') + '0') } -Descending | Select-Object -First 1
if (-not $plat) { throw "No platform with android.jar found in $sdk\platforms" }
$androidJar = Join-Path $plat.FullName 'android.jar'

$jdk = $env:JAVA_HOME
if (-not $jdk -or -not (Test-Path (Join-Path $jdk 'bin\javac.exe'))) {
    $j = Get-Command javac.exe -ErrorAction SilentlyContinue
    if ($j) { $jdk = Split-Path (Split-Path $j.Source) } else { throw "JDK not found. Set JAVA_HOME (JDK 17+)." }
}
$javac = Join-Path $jdk 'bin\javac.exe'
$jar = Join-Path $jdk 'bin\jar.exe'
$keytool = Join-Path $jdk 'bin\keytool.exe'
$aapt2 = Join-Path $bt.FullName 'aapt2.exe'
$d8 = Join-Path $bt.FullName 'd8.bat'
$zipalign = Join-Path $bt.FullName 'zipalign.exe'
$apksigner = Join-Path $bt.FullName 'apksigner.bat'
Write-Host "SDK build-tools $($bt.Name), platform $($plat.Name), JDK $jdk"

# ---- signing key (created once) ----
$ks = Join-Path $sign 'phonesync.p12'
$pwFile = Join-Path $sign 'password.txt'
if (-not (Test-Path $ks)) {
    Step 'Creating signing key (first run only)'
    New-Item -ItemType Directory -Force $sign | Out-Null
    $bytes = New-Object byte[] 24
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $pw = [Convert]::ToBase64String($bytes) -replace '[+/=]', 'x'
    [IO.File]::WriteAllText($pwFile, $pw)
    Run $keytool @('-genkeypair', '-keystore', $ks, '-storetype', 'PKCS12', '-alias', 'phonesync',
        '-keyalg', 'RSA', '-keysize', '3072', '-validity', '10000', '-dname', 'CN=PhoneSync',
        '-storepass', $pw, '-keypass', $pw)
    Write-Host "Signing key saved in $sign. BACK UP this folder." -ForegroundColor Yellow
}
if (-not (Test-Path $pwFile)) { throw "Missing $pwFile (password for the signing key)." }

# ---- clean ----
Step 'Cleaning'
if (Test-Path $build) { Remove-Item -Recurse -Force $build }
New-Item -ItemType Directory -Force $build, "$build\gen", "$build\classes", $dist | Out-Null

# version code = minutes since 2024-01-01 UTC, so every build is newer than the last
$vcode = [int][Math]::Floor(([DateTime]::UtcNow - [DateTime]'2024-01-01').TotalMinutes)
$vname = '1.0.' + (Get-Date -Format 'yyMMdd.HHmm')

# ---- resources + manifest ----
Step 'Compiling resources'
Run $aapt2 @('compile', '--dir', "$mobile\res", '-o', "$build\res.zip")
Run $aapt2 @('link', '-I', $androidJar, '--manifest', "$mobile\AndroidManifest.xml",
    '--min-sdk-version', '26', '--target-sdk-version', '35',
    '--version-code', "$vcode", '--version-name', $vname,
    '--java', "$build\gen", '-o', "$build\base.apk", "$build\res.zip")

# ---- java -> class -> dex ----
Step 'Compiling Java'
$srcs = @(Get-ChildItem "$mobile\src", "$build\gen" -Recurse -Filter *.java | ForEach-Object { $_.FullName })
$srcList = Join-Path $build 'sources.txt'
[IO.File]::WriteAllLines($srcList, ($srcs | ForEach-Object { '"' + ($_ -replace '\\', '/') + '"' }))
Run $javac @('-nowarn', '-Xlint:-options', '-encoding', 'UTF-8', '-source', '8', '-target', '8',
    '-bootclasspath', ($androidJar + ';' + (Join-Path $bt.FullName 'core-lambda-stubs.jar')), '-d', "$build\classes", "@$srcList")
Run $jar @('cf', "$build\classes.jar", '-C', "$build\classes", '.')

Step 'Converting to dex'
Run $d8 @('--release', '--min-api', '26', '--lib', $androidJar, '--output', $build, "$build\classes.jar")

# ---- package ----
Step 'Packaging'
Copy-Item "$build\base.apk" "$build\unsigned.apk"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open("$build\unsigned.apk", 'Update')
try { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$build\classes.dex", 'classes.dex') | Out-Null }
finally { $zip.Dispose() }
Run $zipalign @('-f', '-p', '4', "$build\unsigned.apk", "$build\aligned.apk")

Step 'Signing'
$out = Join-Path $dist 'PhoneSync.apk'
if (Test-Path $out) { Remove-Item -Force $out }
Run $apksigner @('sign', '--ks', $ks, '--ks-key-alias', 'phonesync', '--ks-pass', "file:$pwFile",
    '--out', $out, "$build\aligned.apk")
Run $apksigner @('verify', $out)
Remove-Item -Force "$out.idsig" -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "DONE: $out  (version $vname, code $vcode)" -ForegroundColor Green

if ($Install) {
    Step 'Installing with adb'
    $adb = Join-Path $sdk 'platform-tools\adb.exe'
    Run $adb @('install', '-r', $out)
}
