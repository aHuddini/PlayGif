# Ships a PlayGif release from dev: pre-flight checks, merge dev into main (--no-ff), clean/build/checks/package on
# main, publish the GitHub release (tag X.Y.Z on main, asset PlayGif-X_Y_Z.pext), bring dev level with main, then
# toolbox-verify both manifests. Run it only after the owner has approved the release's manifest entry.
#
#   powershell -ExecutionPolicy Bypass -File scripts/release.ps1 -DryRun   # checks + build on dev, nothing leaves the PC
#   powershell -ExecutionPolicy Bypass -File scripts/release.ps1           # the real release
#
# Title and body come from docs/release_notes/<version>.md: the "**Title:** `...`" line and the "## GitHub release body"
# section. Every check runs before anything is pushed; a failure after publishing stops without rolling back.
param([switch]$DryRun)
$ErrorActionPreference = 'Continue'   # native tools write progress to stderr; exit codes are checked instead

# Tuning
$Repo = 'aHuddini/PlayGif'
$Toolbox = Join-Path $env:LOCALAPPDATA 'Playnite\Toolbox.exe'
$Checks = @('check_description_baseline.ps1', 'check_source_pick.ps1', 'check_strip_scripts.ps1')

$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

$script:mergedLocally = $false
function Fail([string]$message) {
    Write-Host "STOP: $message" -ForegroundColor Red
    if ($script:mergedLocally) {
        # Merged but not pushed: put main back where origin has it so a re-run starts clean
        git checkout --quiet dev; git branch -f main origin/main
        Write-Host 'Local main reset to origin/main; nothing was pushed.'
    }
    exit 1
}
function Step([string]$message) { Write-Host "`n== $message" -ForegroundColor Cyan }
function Run([string]$exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { Fail "$exe $($arguments -join ' ') exited $LASTEXITCODE" }
}

function New-ReleasePackage {
    Step 'Clean, build, checks, package'
    Run dotnet @('clean', '-c', 'Release', '-v', 'q')
    Run dotnet @('build', '-c', 'Release', '-v', 'q')
    foreach ($check in $Checks) { Run powershell @('-ExecutionPolicy', 'Bypass', '-File', "scripts/$check") }
    Run powershell @('-ExecutionPolicy', 'Bypass', '-File', 'scripts/package_extension.ps1')
    $built = Get-ChildItem pext -Filter "PlayGif.*_$underscored.pext" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $built) { Fail "no package for $version in pext/" }
    Copy-Item $built.FullName $pext -Force   # the asset name installer.yaml's PackageUrl points at
}

# ---------------------------------------------------------------- pre-flight
Step 'Pre-flight'
$version = (Get-Content version.txt -Raw).Trim()
$today = Get-Date -Format 'yyyy-MM-dd'
$underscored = $version -replace '\.', '_'
$pext = Join-Path $root "pext\PlayGif-$underscored.pext"
$notesPath = Join-Path $root "docs\release_notes\$version.md"

$branch = (git rev-parse --abbrev-ref HEAD).Trim()
if ($branch -ne 'dev') { Fail "on '$branch', not dev" }
if (git status --porcelain --untracked-files=no) { Fail 'uncommitted changes; commit them first' }

# Parsing catches an un-doubled apostrophe, which Playnite's add-on browser would otherwise hit after publishing
$parse = @'
import sys, yaml
p = yaml.safe_load(open(sys.argv[1], encoding='utf-8-sig'))['Packages'][0]
print(p['Version'], p['ReleaseDate'], p['PackageUrl'], len(p['Changelog']), sep='|')
'@
$top = python -c $parse Manifest/installer.yaml
if ($LASTEXITCODE -ne 0) { Fail 'Manifest/installer.yaml does not parse (an apostrophe not doubled?)' }
$manifestVersion, $manifestDate, $manifestUrl, $manifestItems = $top.Trim() -split '\|'
$expectedUrl = "https://github.com/$Repo/releases/download/$version/PlayGif-$underscored.pext"
if ($manifestVersion -ne $version) { Fail "top manifest entry is $manifestVersion, not $version" }
if ($manifestDate -ne $today) { Fail "manifest ReleaseDate is $manifestDate, not today ($today)" }
if ($manifestUrl -ne $expectedUrl) { Fail "manifest PackageUrl is $manifestUrl, expected $expectedUrl" }
python -c "import yaml,sys; yaml.safe_load(open(sys.argv[1], encoding='utf-8-sig'))" Manifest/Huddini_PlayGif.yaml
if ($LASTEXITCODE -ne 0) { Fail 'Manifest/Huddini_PlayGif.yaml does not parse' }

if (-not (Select-String -Path CHANGELOG.md -SimpleMatch "## [$version] - $today" -Quiet)) {
    Fail "CHANGELOG.md has no '## [$version] - $today' section"
}
if (-not (Select-String -Path README.md -SimpleMatch "v$version" -Quiet)) { Fail "README.md does not mention v$version" }

if (-not (Test-Path $notesPath)) { Fail "no release notes at $notesPath" }
$notes = Get-Content $notesPath -Encoding UTF8
$titleLine = $notes | Where-Object { $_ -match '^\*\*Title:\*\*\s*`([^`]+)`' } | Select-Object -First 1
if (-not $titleLine) { Fail "release notes have no '**Title:** ``...``' line" }
$title = [regex]::Match($titleLine, '`([^`]+)`').Groups[1].Value
$start = [Array]::IndexOf($notes, '## GitHub release body')
if ($start -lt 0) { Fail "release notes have no '## GitHub release body' section" }
$body = @()
for ($i = $start + 1; $i -lt $notes.Count -and $notes[$i] -ne '---'; $i++) { $body += $notes[$i] }
if (-not ($body -join '').Trim()) { Fail 'the GitHub release body is empty' }

Run git @('fetch', 'origin')
if (git ls-remote --tags origin "refs/tags/$version") { Fail "tag $version already exists on origin" }
gh release view $version --repo $Repo 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) { Fail "a GitHub release $version already exists" }
if (-not (Test-Path $Toolbox)) { Fail "toolbox not found at $Toolbox" }
Write-Host "OK: $version '$title', $manifestItems manifest items"

if ($DryRun) {
    New-ReleasePackage
    Write-Host "`nDRY RUN passed. Nothing was merged, pushed or published. Package: $pext" -ForegroundColor Green
    exit 0
}

# ---------------------------------------------------------------- merge, then build what main will hold
Step 'Merge dev into main'
Run git @('checkout', '--quiet', 'main')
Run git @('merge', '--ff-only', '--quiet', 'origin/main')
git merge --no-ff dev -m "Merge dev: release $version"
if ($LASTEXITCODE -ne 0) {
    git merge --abort; git checkout --quiet dev
    Fail 'merging dev into main conflicted; nothing was pushed'
}
$script:mergedLocally = $true
New-ReleasePackage

Step 'Push main, publish, bring dev level'
Run git @('push', 'origin', 'main')
$script:mergedLocally = $false   # main is public now; never reset it from here on
$notesFile = Join-Path $env:TEMP "playgif-notes-$version.md"
$body | Set-Content $notesFile -Encoding UTF8
Run gh @('release', 'create', $version, $pext, '--repo', $Repo, '--target', 'main', '--title', $title,
         '--notes-file', $notesFile, '--latest')
Run git @('checkout', '--quiet', 'dev')
Run git @('merge', '--ff-only', '--quiet', 'main')
Run git @('push', 'origin', 'dev')

# ---------------------------------------------------------------- verify
Step 'Toolbox verify (installer: header + this entry only; verify fetches every PackageUrl it sees)'
$lines = Get-Content Manifest/installer.yaml -Encoding UTF8
$entryStarts = @(for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^  - Version:') { $i } })
$trimmed = if ($entryStarts.Count -gt 1) { $lines[0..($entryStarts[1] - 1)] } else { $lines }
$verifyFile = Join-Path $env:TEMP 'playgif-release-verify.yaml'
$trimmed | Set-Content $verifyFile -Encoding UTF8

$verified = $false
for ($attempt = 1; $attempt -le 3 -and -not $verified; $attempt++) {
    & $Toolbox verify Installer $verifyFile
    $verified = ($LASTEXITCODE -eq 0)
    if (-not $verified -and $attempt -lt 3) { Start-Sleep -Seconds 10 }   # the asset can take a moment to be served
}
if (-not $verified) { Fail "release $version is LIVE but the installer manifest failed verification; check it by hand" }
& $Toolbox verify Addon (Join-Path $root 'Manifest\Huddini_PlayGif.yaml')
if ($LASTEXITCODE -ne 0) { Fail "release $version is LIVE but the addon manifest failed verification" }

Write-Host "`nRELEASED $version and verified: https://github.com/$Repo/releases/tag/$version" -ForegroundColor Green
