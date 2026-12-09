param(
    [string]$Output = "publish",
    [string]$Runtime = "win-x64",
    [switch]$FrameworkDependent
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $dotnet) {
    $dotnet = Join-Path $env:ProgramFiles "dotnet\dotnet.exe"
}
if (-not (Test-Path $dotnet)) {
    throw "dotnet SDK not found. Install .NET 8 SDK first."
}

$publishArgs = @(
    "publish", "src/Butler.Windows",
    "-c", "Release",
    "-r", $Runtime,
    "-o", $Output,
    "-p:DebugType=None",
    "-p:DebugSymbols=false"
)

if (-not $FrameworkDependent) {
    $publishArgs += @(
        "--self-contained", "true",
        "-p:PublishSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:EnableCompressionInSingleFile=true"
    )
}

Write-Host "$dotnet $($publishArgs -join ' ')" -ForegroundColor Cyan
& $dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "Publish failed with exit code $LASTEXITCODE"
}

$exe = Join-Path $Output "Butler.exe"
if (-not (Test-Path $exe)) {
    throw "Publish finished but $exe was not found"
}

# Bundle the Clash Verge installer so FlClash users can auto-migrate.
$installerSource = Join-Path $root "assets\installers"
if (Test-Path $installerSource) {
    $installerDest = Join-Path $Output "installers"
    New-Item -ItemType Directory -Force -Path $installerDest | Out-Null
    Copy-Item (Join-Path $installerSource "*.exe") $installerDest -Force
    Write-Host "Bundled installers: $(Join-Path $installerDest '*.exe')" -ForegroundColor Cyan
}

Write-Host ""
Write-Host "Published: $exe" -ForegroundColor Green
Write-Host "Double-click to run. Settings and logs go to %APPDATA%\Butler on first launch."
