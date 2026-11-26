<#
  Builds ERPPOS-Setup.msi.

    powershell -ExecutionPolicy Bypass -File installer\build.ps1 [-Version 0.1.0]

  1. Publishes the app, the server (Hub) and the server setup helper (self-contained: shop PCs need no .NET).
  2. Downloads MariaDB (pinned version, checked against its SHA-256) once into installer\cache.
  3. Signs our programs and the MSI when a code-signing certificate is configured:
       $env:ERPPOS_SIGN_PFX = path to the .pfx, $env:ERPPOS_SIGN_PASSWORD = its password
     (signtool.exe from the Windows SDK). Without a certificate the MSI is built unsigned.
  4. Builds the MSI with WiX (local dotnet tool, see dotnet-tools.json).
#>
param(
    [string]$Version = "0.1.0",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$here = $PSScriptRoot
$out = Join-Path $here "out"
$cache = Join-Path $here "cache"

# MariaDB 11.4 LTS. Update both values together (sha256sums.txt next to the zip on archive.mariadb.org).
$mariaDbVersion = "11.4.14"
$mariaDbSha256 = "9d9b410eb7b65f6616f29d933d76ee90cf7af4ba179a2d437e0f09f5bf6650df"

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }

# ---- 1. publish -------------------------------------------------------------------------------
Step "Publishing ($Configuration, version $Version)"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
$projects = @{
    "app"   = "src\Apps\ErpPos.Desktop\ErpPos.Desktop.csproj"
    "hub"   = "src\Platform\ErpPos.Platform.Hub\ErpPos.Platform.Hub.csproj"
    "setup" = "src\Apps\ErpPos.ServerSetup\ErpPos.ServerSetup.csproj"
}
foreach ($name in $projects.Keys) {
    dotnet publish (Join-Path $root $projects[$name]) -c $Configuration -r win-x64 --self-contained true `
        -p:Version=$Version -p:DebugType=none -o (Join-Path $out $name) --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Publishing $name failed." }
}

# The installed server reads its real settings from %ProgramData%\ErpPos\hub\hub.json (written by
# the server setup); the development connection string must not ship.
$hubSettings = Join-Path $out "hub\appsettings.json"
$json = Get-Content $hubSettings -Raw | ConvertFrom-Json
$json.ConnectionStrings.Main = ""
$json | ConvertTo-Json -Depth 10 | Set-Content $hubSettings -Encoding utf8
Remove-Item (Join-Path $out "hub\appsettings.Development.json") -ErrorAction SilentlyContinue

# ---- 2. MariaDB -------------------------------------------------------------------------------
Step "MariaDB $mariaDbVersion"
New-Item -ItemType Directory -Force $cache | Out-Null
$zip = Join-Path $cache "mariadb-$mariaDbVersion-winx64.zip"
if (-not (Test-Path $zip)) {
    $url = "https://archive.mariadb.org/mariadb-$mariaDbVersion/winx64-packages/mariadb-$mariaDbVersion-winx64.zip"
    Write-Host "Downloading $url"
    & curl.exe -L --fail -o $zip $url
    if ($LASTEXITCODE -ne 0) { throw "Download failed." }
}
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -ne $mariaDbSha256) {
    Remove-Item $zip
    throw "MariaDB download has the wrong SHA-256 ($hash). It was deleted; run again."
}

$source = Join-Path $cache "mariadb-$mariaDbVersion-winx64"
if (-not (Test-Path $source)) { Expand-Archive $zip -DestinationPath $cache }
$target = Join-Path $out "mariadb"
New-Item -ItemType Directory -Force $target | Out-Null
# Only what the server needs: programs and shared data (no headers, test suite or debug files).
Copy-Item (Join-Path $source "bin") $target -Recurse
Copy-Item (Join-Path $source "share") $target -Recurse
Get-ChildItem $source -File | Where-Object { $_.Name -match '^(COPYING|README|THIRDPARTY)' } | Copy-Item -Destination $target
Get-ChildItem (Join-Path $target "bin") -Include *.pdb, *.lib, mysqltest*, mariadb-test* -Recurse | Remove-Item -Force

# ---- 3. signing (optional) ----------------------------------------------------------------------
function Find-SignTool {
    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    if (Test-Path $kits) {
        Get-ChildItem $kits -Recurse -Filter signtool.exe | Where-Object { $_.FullName -match '\\x64\\' } |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
}

function Sign([string[]]$files) {
    if (-not $env:ERPPOS_SIGN_PFX) { return }
    $signtool = Find-SignTool
    if (-not $signtool) { throw "ERPPOS_SIGN_PFX is set but signtool.exe (Windows SDK) was not found." }
    foreach ($batch in ($files | Group-Object { [int]([array]::IndexOf($files, $_) / 50) })) {
        & $signtool sign /f $env:ERPPOS_SIGN_PFX /p $env:ERPPOS_SIGN_PASSWORD /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $batch.Group
        if ($LASTEXITCODE -ne 0) { throw "Signing failed." }
    }
}

if ($env:ERPPOS_SIGN_PFX) {
    Step "Signing programs"
    Sign (Get-ChildItem $out -Recurse -Include ErpPos.*.exe, ErpPos.*.dll | Select-Object -ExpandProperty FullName)
} else {
    Write-Host "`nNo code-signing certificate configured (ERPPOS_SIGN_PFX): building an unsigned MSI." -ForegroundColor Yellow
}

# ---- 4. MSI -------------------------------------------------------------------------------------
Step "Building the MSI"
Push-Location $root
try {
    dotnet tool restore | Out-Null
    $msi = Join-Path $here "ERPPOS-Setup-$Version.msi"
    $wixArgs = @(
        "build", (Join-Path $here "ErpPos.wxs"), "-arch", "x64", "-ext", "WixToolset.UI.wixext",
        "-d", "Version=$Version", "-d", "SourceDir=$here",
        "-d", "AppDir=$(Join-Path $out 'app')", "-d", "HubDir=$(Join-Path $out 'hub')",
        "-d", "SetupDir=$(Join-Path $out 'setup')", "-d", "MariaDbDir=$target",
        "-o", $msi)
    dotnet wix @wixArgs
    if ($LASTEXITCODE -ne 0) { throw "WiX build failed." }
} finally {
    Pop-Location
}

Step "Validating the MSI (Windows Installer ICE rules)"
# ICE43/ICE57 flag non-advertised shortcuts with an HKLM key path. With Scope="perMachine"
# (ALLUSERS=1) the shortcut folders are the all-users ones, so these two are false alarms.
Push-Location $root
try {
    dotnet wix msi validate $msi -sice ICE43 -sice ICE57
    if ($LASTEXITCODE -ne 0) { throw "MSI validation failed." }
} finally {
    Pop-Location
}

Sign @($msi)
$size = [Math]::Round((Get-Item $msi).Length / 1MB, 1)
Write-Host "`nDone: $msi ($size MB)" -ForegroundColor Green
