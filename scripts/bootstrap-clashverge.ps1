param(
    [string]$Version = "2.5.10",
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $root "assets\installers"
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$fileName = "Clash.Verge_${Version}_x64-setup.exe"
$sha256 = "929DA9303B643B80CE309AB29F618E37A5562F515D1FA55EBF5B86C822504450"
$target = Join-Path $OutDir $fileName

if ((Test-Path $target) -and ((Get-FileHash $target -Algorithm SHA256).Hash -eq $sha256)) {
    Write-Host "Already present: $target" -ForegroundColor Green
    exit 0
}

$urls = @(
    "https://github.com/clash-verge-rev/clash-verge-rev/releases/download/v${Version}/${fileName}",
    "https://mirror.ghproxy.com/https://github.com/clash-verge-rev/clash-verge-rev/releases/download/v${Version}/${fileName}"
)

foreach ($url in $urls) {
    Write-Host "Downloading $url" -ForegroundColor Cyan
    try {
        curl.exe -L --fail --retry 3 --retry-delay 2 -o $target $url
        if ($LASTEXITCODE -ne 0) { continue }
        $hash = (Get-FileHash $target -Algorithm SHA256).Hash
        if ($hash -eq $sha256) {
            Write-Host "OK: $target" -ForegroundColor Green
            exit 0
        }
        Write-Host "SHA256 mismatch ($hash), retry next mirror" -ForegroundColor Yellow
        Remove-Item $target -Force -ErrorAction SilentlyContinue
    } catch {
        Write-Host "Download failed: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

throw "All mirrors failed for $fileName"
