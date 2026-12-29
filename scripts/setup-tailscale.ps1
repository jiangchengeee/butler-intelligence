# Install Tailscale (secure remote access without exposing RDP/SSH to public internet)
# Run: powershell -ExecutionPolicy Bypass -File scripts\setup-tailscale.ps1
$ErrorActionPreference = "Stop"
if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    Write-Host "winget not found; download Tailscale from https://tailscale.com/download"
    exit 1
}
winget install -e --id Tailscale.Tailscale --accept-source-agreements --accept-package-agreements
Write-Host ""
Write-Host "Installed. Open the Tailscale tray icon and sign in (same account on your phone/home PC)."
Write-Host "Then use the 100.x.y.z tailnet IP for RDP/SSH instead of public IP."
