<#
.SYNOPSIS
    Builds a ready-to-run MetaXtract package for another machine (for example a VDI).
.DESCRIPTION
    Builds the UI, publishes the backend in Release (self-contained by default, so the target needs
    no .NET install), adds the package scripts to its scripts\ folder (the scripts\Deploy-* files without
    the prefix, so Deploy-Start.bat becomes scripts\Start.bat, plus Generate-Docs), prompt.md and
    DEPLOYMENT.md as README.md, and zips the result.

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
    # Copy the current data\{database}\extracted and catalog folders into the package.
    [switch]$IncludeData,
    # Skip creating the zip file.
    [switch]$NoZip,
    # Skip running the backend tests before packaging.
    [switch]$SkipTests,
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

# 0. Tests: a package is only built from code that passes them (-SkipTests to skip).
$tests = Join-Path $root 'tests\MetaXtract.Api.Tests'
if ($SkipTests) { Write-Host '==> Tests skipped (-SkipTests)' -ForegroundColor Yellow }
elseif (Test-Path $tests) { Invoke-Step 'Run tests' { dotnet test $tests -nologo } }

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

# 3. Run-only scripts in scripts\ (scripts\Deploy-Start.bat -> scripts\Start.bat, ...) and instructions
Write-Host '==> Add scripts\ (Start, Stop, Generate-Docs), README.md, prompt.md and instructions\' -ForegroundColor Cyan
$outScripts = Join-Path $output 'scripts'
New-Item -ItemType Directory -Path $outScripts -Force | Out-Null
Get-ChildItem $PSScriptRoot -Filter 'Deploy-*' -File | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $outScripts ($_.Name -replace '^Deploy-', '')) -Force
}
Copy-Item (Join-Path $root 'DEPLOYMENT.md') (Join-Path $output 'README.md') -Force
# AI documentation: the prompt and the instructions\ folder with the agent's instruction files (package root),
# plus the script that runs an installed AI agent on them.
Copy-Item (Join-Path $root 'prompt.md') $output -Force
Copy-Item (Join-Path $root 'instructions') $output -Recurse -Force
foreach ($f in 'Generate-Docs.bat', 'Generate-Docs.ps1') { Copy-Item (Join-Path $PSScriptRoot $f) $outScripts -Force }
# data\{database}\extracted receives the generated files; data\{database}\catalog holds the AI documentation, if any.
New-Item -ItemType Directory -Path (Join-Path $output 'data') -Force | Out-Null
if ($IncludeData) {
    # Every database folder with its extracted and catalog subfolders.
    $source = Join-Path $root 'data'
    if (Test-Path $source) {
        $included = @(Get-ChildItem $source -Directory)
        $included | ForEach-Object { Copy-Item $_.FullName (Join-Path $output 'data') -Recurse -Force }
        if ($included.Count) {
            Write-Host "[WARN] -IncludeData: the package contains client sample data (sanitized sample rows) for: $($included.Name -join ', '). Share it only where that data may go." -ForegroundColor Yellow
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
if ($IncludeData) { Write-Host '[WARN] This package includes client sample data from data\ (-IncludeData).' -ForegroundColor Yellow }
Write-Host 'Next: copy it to the target machine, edit appsettings.json, run scripts\Start.bat. See README.md.'
