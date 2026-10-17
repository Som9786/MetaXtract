<#
.SYNOPSIS
    Builds a ready-to-run MetaXtract package for another machine (for example a VDI).
.DESCRIPTION
    Builds the UI, publishes the backend in Release (self-contained by default, so the target needs
    no .NET install), adds the scripts\Deploy-* files without the prefix (Deploy-Start.bat becomes
    Start.bat) and DEPLOYMENT.md as README.md, and zips the result.

    Output: publish\MetaXtract\ and publish\MetaXtract.zip (in the repository root)
.EXAMPLE
    .\scripts\Publish.ps1
.EXAMPLE
    .\scripts\Publish.ps1 -FrameworkDependent -IncludeData
#>
[CmdletBinding()]
param(
    # Smaller package that requires the ASP.NET Core 9 runtime on the target machine.
    [switch]$FrameworkDependent,
    # Copy the current data\extracted and data\catalog files into the package.
    [switch]$IncludeData,
    # Skip creating the zip file.
    [switch]$NoZip,
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$api = Join-Path $root 'src\MetaXtract.Api'
$web = Join-Path $root 'src\metaxtract-ui'
$publishRoot = Join-Path $root 'publish'
$output = Join-Path $publishRoot 'MetaXtract'
$zip = Join-Path $publishRoot 'MetaXtract.zip'

function Invoke-Step([string]$Description, [scriptblock]$Command) {
    Write-Host "==> $Description" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$Description failed (exit code $LASTEXITCODE)." }
}

foreach ($tool in 'dotnet', 'npm') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool was not found on this machine." }
}

# 1. UI -> src\MetaXtract.Api\wwwroot (always rebuilt so the package has the current UI)
Push-Location $web
try {
    if (-not (Test-Path 'node_modules')) { Invoke-Step 'Install UI packages' { npm install --no-audit --no-fund } }
    Invoke-Step 'Build UI' { npm run build }
}
finally { Pop-Location }

# 2. Backend (Release). The previous package folder is replaced; it only ever contains publish output.
if (Test-Path $output) { Remove-Item $output -Recurse -Force }
$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
Invoke-Step "Publish backend (Release, $Runtime, self-contained=$selfContained)" {
    # Single-file exe (runtime and DLLs bundled) and English-only resources keep the folder short.
    dotnet publish $api -c Release -r $Runtime --self-contained $selfContained -o $output -nologo `
        -p:DebugType=None -p:DebugSymbols=false `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:SatelliteResourceLanguages=en
}
# Not used when run from the package: dev settings, IIS config, Swagger XML (Development only),
# MapStaticAssets manifest (the UI is served with UseStaticFiles).
foreach ($unused in 'appsettings.Development.json', 'web.config', 'MetaXtract.Api.xml',
                    'MetaXtract.Api.staticwebassets.endpoints.json') {
    Remove-Item (Join-Path $output $unused) -ErrorAction SilentlyContinue
}

# 3. Run-only scripts and instructions (scripts\Deploy-Start.bat -> Start.bat, ...)
Write-Host '==> Add Start/Stop scripts, README.md and the AI documentation prompt' -ForegroundColor Cyan
Get-ChildItem $PSScriptRoot -Filter 'Deploy-*' -File | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $output ($_.Name -replace '^Deploy-', '')) -Force
}
Copy-Item (Join-Path $root 'DEPLOYMENT.md') (Join-Path $output 'README.md') -Force
# AI documentation: the prompt plus the script that runs an installed AI agent on it.
Copy-Item (Join-Path $root 'AI-DOCUMENTATION-PROMPT.md') $output -Force
foreach ($f in 'Generate-Docs.bat', 'Generate-Docs.ps1') { Copy-Item (Join-Path $PSScriptRoot $f) $output -Force }
# data\extracted receives the generated files; data\catalog holds the AI documentation, if any.
New-Item -ItemType Directory -Path (Join-Path $output 'data\extracted') -Force | Out-Null
if ($IncludeData) {
    foreach ($folder in 'data\extracted', 'data\catalog') {
        $source = Join-Path $root $folder
        if (Test-Path $source) {
            $target = Join-Path $output $folder
            New-Item -ItemType Directory -Path $target -Force | Out-Null
            Copy-Item (Join-Path $source '*') $target -Recurse -Force
        }
    }
}

# 4. Zip
if (-not $NoZip) {
    Write-Host '==> Create zip' -ForegroundColor Cyan
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip
}

$sizeMb = [math]::Round(((Get-ChildItem $output -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)
Write-Host ''
Write-Host "Package ready: $output ($sizeMb MB)" -ForegroundColor Green
if (-not $NoZip) { Write-Host "Zip:           $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)" -ForegroundColor Green }
Write-Host 'Next: copy it to the target machine, edit appsettings.json, run Start.bat. See README.md.'
