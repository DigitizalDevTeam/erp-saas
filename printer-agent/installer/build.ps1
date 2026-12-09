<#
  Builds PosPrinterAgent-Setup-<version>.msi.

    powershell -ExecutionPolicy Bypass -File installer\build.ps1 [-Version 1.2.8]

  1. Publishes the agent as one self-contained exe (the PC needs no .NET).
  2. Signs the exe and the MSI when a code-signing certificate is configured:
       $env:ERPPOS_SIGN_PFX = path to the .pfx, $env:ERPPOS_SIGN_PASSWORD = its password
     (signtool.exe from the Windows SDK). Without a certificate the MSI is built unsigned.
  3. Builds the MSI with WiX (local dotnet tool, see ..\dotnet-tools.json).
  Version: -Version, else the <Version> in PosPrinterAgent.csproj.
#>
param(
    [string]$Version = "",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$here = $PSScriptRoot
$out = Join-Path $here "out"
$publish = Join-Path $out "publish"

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }

if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root "PosPrinterAgent.csproj"))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}

# ---- 1. publish -------------------------------------------------------------------------------
Step "Publishing ($Configuration, version $Version)"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish (Join-Path $root "PosPrinterAgent.csproj") -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version=$Version -p:DebugType=none `
    -p:EnableCompressionInSingleFile=false `
    -o $publish --nologo -v quiet
# The exe is left uncompressed on purpose: the MSI cabinet (LZX) compresses it far better (MSI ~49 MB
# instead of ~65 MB) and the installed agent starts faster, as it no longer unpacks itself on every launch.
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# ---- 2. sign (optional) -----------------------------------------------------------------------
function Sign($file) {
    if (-not $env:ERPPOS_SIGN_PFX) { return }
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw "signtool.exe not found (install the Windows SDK)" }
    & $signtool.FullName sign /f $env:ERPPOS_SIGN_PFX /p $env:ERPPOS_SIGN_PASSWORD /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $file
    if ($LASTEXITCODE -ne 0) { throw "signing $file failed" }
}
if ($env:ERPPOS_SIGN_PFX) { Step "Signing the exe"; Sign (Join-Path $publish "PosPrinterAgent.exe") }
else { Write-Host "`nNo code-signing certificate configured (ERPPOS_SIGN_PFX): building an unsigned MSI." -ForegroundColor Yellow }

# The Add/Remove Programs icon: a small .ico taken from the exe (pointing WiX at the exe itself would embed it twice).
$icon = Join-Path $out "agent.ico"
Add-Type -AssemblyName System.Drawing
$ico = [System.Drawing.Icon]::ExtractAssociatedIcon((Join-Path $publish "PosPrinterAgent.exe"))
$stream = [System.IO.File]::Create($icon)
try { $ico.Save($stream) } finally { $stream.Dispose(); $ico.Dispose() }

# ---- 3. MSI -----------------------------------------------------------------------------------
Step "Building the MSI"
Push-Location $root
try {
    dotnet tool restore | Out-Null
    $msi = Join-Path $here "PosPrinterAgent-Setup-$Version.msi"
    dotnet wix extension add -g WixToolset.UI.wixext/5.0.2 | Out-Null
    dotnet wix build (Join-Path $here "PosPrinterAgent.wxs") -arch x64 -ext WixToolset.UI.wixext `
        -d "Version=$Version" -d "PublishDir=$publish" -d "SourceDir=$here" -d "IconFile=$icon" -o $msi
    if ($LASTEXITCODE -ne 0) { throw "wix build failed" }
    Remove-Item (Join-Path $here "*.wixpdb") -ErrorAction SilentlyContinue

    Step "Validating the MSI (Windows Installer ICE rules)"
    dotnet wix msi validate $msi -sice ICE57 -sice ICE91
    if ($LASTEXITCODE -ne 0) { throw "MSI validation failed" }
}
finally { Pop-Location }

Sign $msi
$size = "{0:N1} MB" -f ((Get-Item $msi).Length / 1MB)
Write-Host "`nDone: $msi ($size)" -ForegroundColor Green

# The ERP's Printer Settings modal links to public/downloads/print-agent/PosPrinterAgent-Setup.msi
# (config/printer_agent.php). Copy it there; upload that file to the server and set the same version
# in config/printer_agent.php.
$download = Join-Path (Split-Path -Parent $root) "public\downloads\print-agent"
New-Item -ItemType Directory -Force $download | Out-Null
Copy-Item $msi (Join-Path $download "PosPrinterAgent-Setup.msi") -Force
Write-Host "Copied to $download\PosPrinterAgent-Setup.msi" -ForegroundColor Green
$cfgVersion = (Select-String -Path (Join-Path (Split-Path -Parent $root) "config\printer_agent.php") -Pattern "'version'\s*=>\s*'([^']+)'").Matches.Groups[1].Value
if ($cfgVersion -ne $Version) { Write-Host "config/printer_agent.php says version $cfgVersion; set it to $Version." -ForegroundColor Yellow }
