param(
    [string]$Target = "",
    [string]$Name = "Butler"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Target)) {
    $Target = Join-Path $root "publish\Butler.exe"
}

if (-not (Test-Path $Target)) {
    throw "Target not found: $Target (publish first with scripts/publish.ps1)"
}

$Target = (Resolve-Path $Target).Path
$desktop = [Environment]::GetFolderPath("Desktop")
$shortcutPath = Join-Path $desktop ($Name + ".lnk")

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $Target
$shortcut.WorkingDirectory = Split-Path -Parent $Target
$shortcut.IconLocation = "$Target,0"
$shortcut.Description = "Butler Intelligence"
$shortcut.Save()

Write-Host "Shortcut created: $shortcutPath" -ForegroundColor Green
