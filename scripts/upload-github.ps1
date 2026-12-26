# ===================================================================
# scripts/upload-github.ps1 - commits everything on the current branch
# and uploads that branch to GitHub (origin). Called by upload-github.bat.
#
# Rules it never breaks:
#   - never commits on or uploads main/master
#   - never uses force: if GitHub has newer commits it stops and says so
#   - never uploads settings/keys/backups, or a file over 50 MB
# ASCII only (Windows PowerShell 5.1 reads files without BOM as ANSI).
# -Message / -Yes skip the questions (used for automated checks).
# ===================================================================
param([string]$Message, [switch]$Yes)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

function Stop-Upload([string]$Text) {
    Write-Host ''
    Write-Host "[STOPPED] $Text" -ForegroundColor Red
    exit 1
}

function Invoke-Git([string]$FailText, [string[]]$GitArgs) {
    & git @GitArgs
    if ($LASTEXITCODE -ne 0) { Stop-Upload $FailText }
}

if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Stop-Upload 'Git is not installed. Get it from https://git-scm.com/download/win' }

$branch = & git symbolic-ref --short -q HEAD
if (-not $branch) { Stop-Upload 'Not on a branch (or this folder is not a Git project).' }
if ($branch -in 'main', 'master') { Stop-Upload "You are on '$branch'. Work is uploaded from a separate branch only: git switch -c my-branch" }

$origin = & git config --get remote.origin.url
if (-not $origin) { Stop-Upload 'No GitHub address (remote "origin") is set for this project.' }
if (-not (& git config user.name) -or -not (& git config user.email)) {
    Stop-Upload 'Git does not know your name yet. Run: git config --global user.name "..."  and  git config --global user.email "..."'
}
if (& git diff --name-only --diff-filter=U) { Stop-Upload 'There are unresolved merge conflicts. Resolve them first.' }

Write-Host "GitHub : $origin"
Write-Host "Branch : $branch"

# Files that changed or are new (ignored files such as appsettings.Local.json never appear here).
# core.quotepath=false keeps Arabic file names readable.
$changed = @(& git -c core.quotepath=false ls-files --modified --others --exclude-standard | Sort-Object -Unique)
$changed += @(& git -c core.quotepath=false diff --cached --name-only)
$changed = @($changed | Where-Object { $_ } | Sort-Object -Unique)
$existing = @($changed | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })

$forbiddenNames = '(^|/)(appsettings\.Local\.json|key\.properties|google-services\.json|GoogleService-Info\.plist|\.env(\..+)?|id_(rsa|ed25519))$|\.(pfx|p12|pem|key|jks|keystore|bak|mdf|ldf|db|sqlite)$'
$secretText = 'ghp_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|-----BEGIN [A-Z ]*PRIVATE KEY-----|\b[0-9]{8,10}:AA[A-Za-z0-9_-]{30,}'
$blocked = @()
foreach ($file in $existing) {
    if ($file -match $forbiddenNames) { $blocked += "$file  (settings, key or backup file)"; continue }
    $length = (Get-Item -LiteralPath $file -Force).Length
    if ($length -gt 50MB) { $blocked += "$file  (over 50 MB)"; continue }
    if ($length -lt 2MB -and (Select-String -LiteralPath $file -Pattern $secretText -CaseSensitive -Quiet)) { $blocked += "$file  (contains a secret key)" }
}
if ($blocked.Count) {
    Write-Host ''
    $blocked | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
    Stop-Upload 'These files must not go to GitHub. Remove the secret, or add the file to .gitignore, then run again. Nothing was uploaded.'
}

if ($changed.Count) {
    Write-Host ''
    Write-Host "Files to upload: $($changed.Count)"
    $changed | Select-Object -First 40 | ForEach-Object {
        if (Test-Path -LiteralPath $_) { Write-Host "  $_" } else { Write-Host "  $_  (deleted)" }
    }
    if ($changed.Count -gt 40) { Write-Host "  ... and $($changed.Count - 40) more (git status shows all)" }
} else {
    Write-Host 'No new changes; uploading commits that are not on GitHub yet.'
}

if (-not $Yes) {
    Write-Host ''
    if ((Read-Host "Upload to branch '$branch'? (y/n)") -notmatch '^\s*(y|yes)\s*$') { Stop-Upload 'Cancelled. Nothing was changed.' }
}

Write-Host ''
Write-Host 'Checking GitHub (a browser window may ask you to sign in the first time)...'
$remoteLine = & git ls-remote --heads origin "refs/heads/$branch"
if ($LASTEXITCODE -ne 0) { Stop-Upload 'Could not reach GitHub. Check the internet connection and that you are signed in. Nothing was changed.' }
if ($remoteLine) {
    Invoke-Git 'Could not download the latest state of the branch.' @('fetch', '--quiet', 'origin', "+refs/heads/${branch}:refs/remotes/origin/$branch")
    & git merge-base --is-ancestor "refs/remotes/origin/$branch" HEAD
    if ($LASTEXITCODE -ne 0) { Stop-Upload "GitHub has newer commits on '$branch' that are not on this computer. Commit your work, run: git pull --rebase origin $branch  and then try again. Nothing was uploaded." }
}

if ($changed.Count) {
    if (-not $Message -and -not $Yes) { $Message = Read-Host 'Short description of the change (Enter = automatic)' }
    if (-not $Message -or -not $Message.Trim()) { $Message = "Update $(Get-Date -Format 'yyyy-MM-dd HH:mm')" }

    Invoke-Git 'Could not prepare the files.' @('-c', 'core.safecrlf=false', 'add', '--all')
    # The message goes through a UTF-8 file so Arabic text and quotes arrive unchanged.
    $messageFile = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllText($messageFile, $Message.Trim(), (New-Object System.Text.UTF8Encoding $false))
        Invoke-Git 'The commit failed - see the message above. Nothing was uploaded.' @('commit', '--quiet', '-F', $messageFile)
    } finally { Remove-Item -LiteralPath $messageFile -ErrorAction SilentlyContinue }
}

Invoke-Git 'The upload failed - see the message above. Your work is saved on this computer; run the script again to retry.' @('push', '-u', 'origin', "refs/heads/${branch}:refs/heads/$branch")

Write-Host ''
Write-Host "[OK] Uploaded branch '$branch'. main was not touched." -ForegroundColor Green
$page = $origin -replace '\.git$', ''
if ($page -match '^https://github\.com/') { Write-Host "$page/tree/$branch" }
exit 0
