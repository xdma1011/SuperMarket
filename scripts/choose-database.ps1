# First install of a shop: choose the database engine ONCE, create the database and remember the choice in
# <API>\appsettings.Local.json (not in git, so updates never overwrite it). There is no data transfer between engines.
# Called by choose-database.bat / setup.bat. All values can also be passed as parameters (no prompts).
param(
    [Parameter(Mandatory = $true)][string]$ApiProject,
    [Parameter(Mandatory = $true)][string]$DbProject,
    [ValidateSet('SqlServer', 'PostgreSql')][string]$Provider,
    [string]$Server,
    [string]$Database,
    [string]$User,
    [string]$Password
)

$ErrorActionPreference = 'Stop'
$settingsPath = Join-Path (Split-Path -Parent $ApiProject) 'appsettings.Local.json'

if (Test-Path -LiteralPath $settingsPath) {
    $current = (Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json).Database.Provider
    Write-Host "This shop already uses: $current"
    Write-Host "The choice is made once - data is NOT moved between SQL Server and PostgreSQL."
    Write-Host "Settings file: $settingsPath"
    exit 0
}

# Prompts only when nothing was passed for the provider (interactive install).
$interactive = -not $Provider

function Read-Value([string]$label, [string]$default) {
    $answer = Read-Host "$label [$default]"
    if ([string]::IsNullOrWhiteSpace($answer)) { return $default }
    return $answer.Trim()
}

function Read-Secret([string]$label) {
    $secure = Read-Host $label -AsSecureString
    return (New-Object System.Net.NetworkCredential('', $secure)).Password
}

if ($interactive) {
    Write-Host 'Which database will this shop use? This is chosen ONCE.'
    Write-Host '  Enter) This shop already works with its database - change nothing'
    Write-Host '  1) SQL Server   (Express is free, up to 10 GB)'
    Write-Host '  2) PostgreSQL   (free, version 18 or newer)'
    do { $choice = "$(Read-Host 'New shop: type 1 or 2 (existing shop: just press Enter)')".Trim() } until ($choice -eq '' -or $choice -eq '1' -or $choice -eq '2')
    if ($choice -eq '') {
        Write-Host 'Nothing changed - the current settings in appsettings.json stay in use.'
        exit 0
    }
    $Provider = if ($choice -eq '1') { 'SqlServer' } else { 'PostgreSql' }
}

$defaultServer = if ($Provider -eq 'SqlServer') { 'localhost\SQLEXPRESS' } else { 'localhost:5432' }
if (-not $Server) { $Server = if ($interactive) { Read-Value 'Server' $defaultServer } else { $defaultServer } }
if (-not $Database) { $Database = if ($interactive) { Read-Value 'Database name' 'sprmrkt' } else { 'sprmrkt' } }

$builder = New-Object System.Data.Common.DbConnectionStringBuilder
if ($Provider -eq 'SqlServer') {
    if ($interactive -and -not $User) { $User = Read-Host 'SQL login (leave empty for Windows authentication)' }
    $builder['Server'] = $Server
    $builder['Database'] = $Database
    if ($User) {
        if (-not $Password -and $interactive) { $Password = Read-Secret 'Password' }
        $builder['User Id'] = $User
        $builder['Password'] = $Password
    }
    else {
        $builder['Trusted_Connection'] = 'True'
    }
    $builder['TrustServerCertificate'] = 'True'
}
else {
    if (-not $User) { $User = if ($interactive) { Read-Value 'User' 'postgres' } else { 'postgres' } }
    if (-not $Password -and $interactive) { $Password = Read-Secret 'Password' }
    $parts = $Server.Split(':')
    $builder['Host'] = $parts[0]
    $builder['Port'] = if ($parts.Length -gt 1) { $parts[1] } else { '5432' }
    $builder['Database'] = $Database
    $builder['Username'] = $User
    if ($Password) { $builder['Password'] = $Password }
}

# A separate token signing key for every shop, so a token from one installation is useless on another.
$keyBytes = New-Object byte[] 48
$random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$random.GetBytes($keyBytes)
$random.Dispose()

$signingKey = [Convert]::ToBase64String($keyBytes)

# The settings reach dotnet ef through environment variables, and the file is written only after the database
# was created - so a closed window or Ctrl+C never leaves a shop that looks installed but is not.
$env:Database__Provider = $Provider
$env:ConnectionStrings__DefaultConnection = $builder.ConnectionString
$env:Jwt__SigningKey = $signingKey

Write-Host ''
Write-Host "Creating the database and tables ($Provider)..."
Push-Location (Split-Path -Parent (Split-Path -Parent $ApiProject))
try {
    dotnet tool restore
    if ($LASTEXITCODE -eq 0) { dotnet ef database update --project $DbProject --startup-project $ApiProject }
    $result = $LASTEXITCODE
}
finally {
    Pop-Location
    $env:Database__Provider = $null
    $env:ConnectionStrings__DefaultConnection = $null
    $env:Jwt__SigningKey = $null
}

if ($result -ne 0) {
    Write-Host ''
    Write-Host '[FAILED] Could not create the database (see the error above). Nothing was saved - check the server and login, then run again.'
    exit 1
}

$settings = [ordered]@{
    Database          = [ordered]@{ Provider = $Provider }
    ConnectionStrings = [ordered]@{ DefaultConnection = $builder.ConnectionString }
    Jwt               = [ordered]@{ SigningKey = $signingKey }
}
[System.IO.File]::WriteAllText($settingsPath, ($settings | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))

Write-Host ''
Write-Host "Done. This shop uses $Provider."
Write-Host "Saved in: $settingsPath (contains the database password - keep this computer's account protected)."
exit 0
