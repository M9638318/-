[CmdletBinding()]
param(
    [string]$ProcessName = "Osmium"
)

$ErrorActionPreference = "Stop"
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "请用管理员身份打开 PowerShell 后重新运行此脚本。"
    exit 1
}

$process = Get-Process -Name $ProcessName -ErrorAction SilentlyContinue |
    Where-Object { -not $_.HasExited -and $_.Path } |
    Select-Object -First 1
if (-not $process) {
    Write-Error "找不到正在运行的 Osmium.exe。请先启动 Osmium LAN Edition，再运行本脚本。"
    exit 1
}

$program = $process.Path

$profiles = @(Get-NetConnectionProfile -ErrorAction SilentlyContinue)
$publicProfiles = @($profiles | Where-Object { $_.NetworkCategory -eq "Public" })
if ($publicProfiles.Count -gt 0) {
    Write-Warning "检测到 Public 网络配置文件：$($publicProfiles.InterfaceAlias -join ', ')。"
    Write-Warning "为避免在不可信网络开放端口，本脚本不会给 Public 配置文件放行。"
    Write-Warning "请仅在可信家庭/办公网络中，将 Windows 网络配置改为 Private，然后重新运行脚本。"
}

$tcpRule = "Osmium-LAN-TCP-47992"
$udpRule = "Osmium-LAN-UDP-LocalSubnet"
Get-NetFirewallRule -Name $tcpRule,$udpRule -ErrorAction SilentlyContinue |
    Remove-NetFirewallRule -ErrorAction SilentlyContinue

New-NetFirewallRule -Name $tcpRule -DisplayName "Osmium LAN pairing (TCP 47992)" `
    -Direction Inbound -Action Allow -Enabled True -Profile Private `
    -Program $program -Protocol TCP -LocalPort 47992 -RemoteAddress LocalSubnet | Out-Null

# Native media uses dynamically allocated UDP ports. Scope the app rule to
# the private Windows profile and the local subnet, never Public profile/WAN.
New-NetFirewallRule -Name $udpRule -DisplayName "Osmium LAN media/discovery (UDP, local subnet)" `
    -Direction Inbound -Action Allow -Enabled True -Profile Private `
    -Program $program -Protocol UDP -LocalPort Any -RemoteAddress LocalSubnet | Out-Null

Write-Host "已创建局域网防火墙规则：" -ForegroundColor Green
Write-Host "  程序：$program"
Write-Host "  TCP：47992（配对/加密控制）"
Write-Host "  UDP：本机程序动态端口（发现/媒体直连）"
Write-Host "范围仅限 Private 配置文件和 LocalSubnet。"
Write-Host "请确认当前 Wi-Fi/以太网网络配置文件为 Private；Public 网络不会被放行。"
Get-NetFirewallRule -Name $tcpRule,$udpRule | Select-Object DisplayName,Enabled,Profile,Action | Format-Table -AutoSize
