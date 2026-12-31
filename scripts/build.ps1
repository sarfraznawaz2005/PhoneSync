# Builds both apps for a release into release\ and checks them. Publishes nothing and does not touch dist\.
. "$PSScriptRoot\common.ps1"
Set-Location $Root
Need-Tool dotnet 'Install the .NET 8 SDK.'
$version = Get-Version
function Fail($why) { Write-Host "`n$why" -ForegroundColor Red; exit 1 }

# The APK in dist\ is used again when the phone code did not change since it was committed.
$apkCommit = Quiet { git log -1 --format=%H -- dist/PhoneSync.apk }
$newApk = $true
if ($apkCommit -and (Test-Path "$Dist\PhoneSync.apk")) {
    Quiet { git diff --quiet $apkCommit -- mobile dist/PhoneSync.apk }
    $newApk = $LASTEXITCODE -ne 0 -or [bool](git status --porcelain -- mobile)
}
if ($newApk) {
    # create-apk.ps1 makes a new key when there is none. Phones would refuse an update signed with a new key.
    foreach ($f in 'phonesync.p12', 'password.txt') {
        if (-not (Test-Path "$Root\mobile\signing\$f")) { Fail "mobile\signing\$f is missing. Put your backup of that folder back. A new key would break updates on every phone." }
    }
}
if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
New-Item -ItemType Directory -Force $Out | Out-Null

Write-Host "== PC app $version" -ForegroundColor Cyan
dotnet publish "$Root\PhoneSync.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o $Out -v q -nologo
if ($LASTEXITCODE -ne 0) { Fail 'The PC app did not build. The reason is above.' }
Write-Host '== Phone app' -ForegroundColor Cyan
if ($newApk) {
    powershell -NoProfile -ExecutionPolicy Bypass -File "$Root\create-apk.ps1" -OutDir $Out
    if ($LASTEXITCODE -ne 0) { Fail 'The phone app did not build. The reason is above.' }
} else {
    Write-Host 'The phone code did not change: using the APK from dist.'
    Copy-Item "$Dist\PhoneSync.apk" $Out
}
Write-Host '== Checks' -ForegroundColor Cyan
$exe = "$Out\PhoneSync.exe"; $apk = "$Out\PhoneSync.apk"
foreach ($f in $exe, $apk) { if (-not (Test-Path $f)) { Fail "$f was not made." } }
$says = (Get-Item $exe).VersionInfo.FileVersion
if ($says -ne "$version.0") { Fail "The PC app says version '$says', not $version." }
$raw = [IO.File]::ReadAllBytes($exe)
foreach ($enc in [Text.Encoding]::GetEncoding(28591), [Text.Encoding]::Unicode) {
    if ($enc.GetString($raw).IndexOf($env:USERPROFILE, [StringComparison]::OrdinalIgnoreCase) -ge 0) { Fail 'The PC app contains the user folder of this PC.' }
}
if ($newApk) {
    # Same signing key as the last APK in dist\, or phones cannot update.
    $sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, "$env:LOCALAPPDATA\Android\Sdk") | Where-Object { $_ } | Select-Object -First 1
    $signer = Get-ChildItem "$sdk\build-tools\*\apksigner.bat" | Sort-Object { [version]($_.Directory.Name -replace '[^0-9.]', '') } | Select-Object -Last 1
    function Get-Cert($file) {
        $m = [regex]::Match((Quiet { & $signer.FullName verify --print-certs $file } | Out-String), 'SHA-256 digest: ([0-9a-f]{64})')
        if (-not $m.Success) { Fail "Cannot read the signature of $file." }
        $m.Groups[1].Value
    }
    if ((Test-Path "$Dist\PhoneSync.apk") -and (Get-Cert $apk) -ne (Get-Cert "$Dist\PhoneSync.apk")) { Fail 'The phone app is signed with a different key than the last one. Phones could not update.' }
}
Write-Host 'All fine.'
Write-Host "Done: $Out" -ForegroundColor Green
exit 0
