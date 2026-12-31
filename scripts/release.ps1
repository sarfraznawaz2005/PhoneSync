# The whole release: checks, version, build, notes, commit, push, GitHub release.
# Nothing leaves this PC before "Publish", and every stop until then puts the old version number back.
param([string]$Version, [string]$NotesFile)
. "$PSScriptRoot\common.ps1"
. "$PSScriptRoot\notes.ps1"
if ($NotesFile) { $NotesFile = (Resolve-Path $NotesFile).Path }
Set-Location $Root
$proj = Join-Path $Root 'PhoneSync.csproj'
$text = [IO.File]::ReadAllText($proj)
$changed = $false

function Stop-Release($why) {
    if ($changed) { [IO.File]::WriteAllText($proj, $text) }
    Write-Host "`n$why`nNothing was published." -ForegroundColor Red
    exit 1
}

Write-Host '== Checks' -ForegroundColor Cyan
Need-Tool git 'Install Git from https://git-scm.com'
Need-Tool gh 'Install GitHub CLI from https://cli.github.com, then run: gh auth login'
$now = Get-Version
Write-Host "Current version: $now"
if (-not $Version) { $Version = (Read-Host 'New version').Trim() }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { Stop-Release 'Give the version as three numbers, for example 1.0.0.' }
# The same number is fine as long as it is not on GitHub yet.
if ([version]$Version -lt [version]$now) { Stop-Release "$Version is lower than the current version $now." }
Quiet { gh auth status } | Out-Null
if ($LASTEXITCODE -ne 0) { Stop-Release 'GitHub does not know you. Run this once, then try again:  gh auth login' }
Quiet { git fetch --tags --quiet }
if ($LASTEXITCODE -ne 0) { Stop-Release 'Cannot reach GitHub. Check the internet connection, then try again.' }
if ((git branch --show-current) -ne 'main') { Stop-Release 'Releases are made from the branch main. Switch to it first.' }
$behind = Quiet { git rev-list --count 'HEAD..@{u}' }
if ($LASTEXITCODE -ne 0) { Stop-Release 'This branch is not on GitHub yet. Push it once first.' }
if ([int]$behind) { Stop-Release "GitHub has $behind commit(s) that this PC does not have. Run  git pull  first." }
$online = @(Quiet { gh release list --limit 100 --json tagName --jq '.[].tagName' })
if ($LASTEXITCODE -ne 0) { Stop-Release 'GitHub did not give the list of releases. Try again later.' }
if ($online -contains "v$Version") { Stop-Release "Version $Version is already on GitHub. Take a higher number." }
$open = @(git status --porcelain)
# Uncommitted work would be published without the check for keys in push.bat.
if ($open) { Stop-Release "These changes are not committed:`n  $($open -join "`n  ")`nRun push.bat first, then release.bat again." }

$changed = $true
[IO.File]::WriteAllText($proj, ([regex]'<Version>[^<]*</Version>').Replace($text, "<Version>$Version</Version>", 1))
powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\build.ps1"
if ($LASTEXITCODE -ne 0) { Stop-Release 'The build failed. The reason is above.' }
$files = "$Out\PhoneSync.exe", "$Out\PhoneSync.apk"   # the README links to these names
$notes = "$Out\notes-$Version.md"
if ($NotesFile) { Copy-Item $NotesFile $notes } else { New-Notes $notes | Out-Null }
Write-Host "`n$([IO.File]::ReadAllText($notes))"

Write-Host '== Publish' -ForegroundColor Cyan
# dist\ gets the same files. A running program can be renamed, not replaced: the old one goes to bin\ (not committed).
try {
    New-Item -ItemType Directory -Force "$Root\bin" | Out-Null
    if (Test-Path "$Dist\PhoneSync.exe") { Move-Item "$Dist\PhoneSync.exe" "$Root\bin\PhoneSync-old-$(Get-Date -Format yyMMddHHmmss).exe" }
    Copy-Item -Force $files $Dist
} catch {
    Quiet { git checkout -- dist }
    Stop-Release "Cannot update dist: $_"
}
if (git status --porcelain) {
    git commit --quiet -m "chore(release): PhoneSync $Version" -- PhoneSync.csproj dist
    if ($LASTEXITCODE -ne 0) { Stop-Release 'git commit failed. The reason is above.' }
}
$changed = $false # the new number is in a commit now
function Stop-Late($why) { Write-Host "`n$why`nThe commit is safe on this PC. Solve the problem, then run release.bat again with $Version." -ForegroundColor Red; exit 1 }
$ErrorActionPreference = 'Continue' # git and gh write normal messages to stderr
git push --quiet
if ($LASTEXITCODE -ne 0) { Stop-Late 'git push failed. The reason is above.' }
# --target: the tag goes on exactly this commit.
gh release create "v$Version" $files --target (git rev-parse HEAD) --title "PhoneSync $Version" --notes-file $notes
if ($LASTEXITCODE -ne 0) { Stop-Late 'GitHub did not take the release. The reason is above.' }
$want = @($files | ForEach-Object { 'sha256:' + (Get-FileHash $_ -Algorithm SHA256).Hash.ToLower() } | Sort-Object) -join ' '
for ($i = 0; $i -lt 5; $i++) {
    $there = @(Quiet { gh release view "v$Version" --json assets --jq '.assets[].digest' } | Sort-Object) -join ' '
    if ($there -eq $want) { break }
    Start-Sleep -Seconds 2 # GitHub may need a moment
}
if ($there -ne $want) {
    Write-Host "`nThe release is online, but its files are not the same as on this PC. Delete that release on GitHub, then run release.bat again with $Version." -ForegroundColor Red
    exit 1
}
Quiet { git fetch --tags --quiet }
Write-Host "`nPublished: PhoneSync $Version. If PhoneSync is running, restart it to use the new version." -ForegroundColor Green
exit 0
