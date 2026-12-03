[CmdletBinding()]
param()

$ErrorActionPreference = "Continue"
Write-Host "=== Osmium LAN diagnosis ===" -ForegroundColor Cyan
Write-Host "Time: $(Get-Date -Format o)"
Write-Host "Computer: $env:COMPUTERNAME"

Write-Host "`n[Network profiles]" -ForegroundColor Yellow
Get-NetConnectionProfile | Select-Object InterfaceAlias,NetworkCategory,IPv4Connectivity | Format-Table -AutoSize

Write-Host "`n[Private IPv4 addresses]" -ForegroundColor Yellow
Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -match '^(10\.|192\.168\.|172\.(1[6-9]|2[0-9]|3[01])\.|169\.254\.)' } |
    Select-Object InterfaceAlias,IPAddress,PrefixLength,AddressState | Format-Table -AutoSize

Write-Host "`n[TCP 47992 listener]" -ForegroundColor Yellow
$tcp = Get-NetTCPConnection -State Listen -LocalPort 47992 -ErrorAction SilentlyContinue
if ($tcp) { $tcp | Select-Object LocalAddress,LocalPort,OwningProcess | Format-Table -AutoSize }
else { Write-Host "NO LISTENER on TCP 47992" -ForegroundColor Red }

Write-Host "`n[UDP 47991 discovery listener]" -ForegroundColor Yellow
$udp = Get-NetUDPEndpoint -LocalPort 47991 -ErrorAction SilentlyContinue
if ($udp) { $udp | Select-Object LocalAddress,LocalPort,OwningProcess | Format-Table -AutoSize }
else { Write-Host "NO UDP endpoint on 47991 (discovery is unavailable)" -ForegroundColor Red }

Write-Host "`n[Osmium firewall rules]" -ForegroundColor Yellow
$rules = Get-NetFirewallRule -Name "Osmium-LAN-TCP-47992","Osmium-LAN-UDP-LocalSubnet" -ErrorAction SilentlyContinue
if ($rules) {
    $rules | Select-Object DisplayName,Enabled,Direction,Action,Profile | Format-Table -AutoSize
    foreach ($rule in $rules) { $rule | Get-NetFirewallPortFilter | Format-List Protocol,LocalPort }
} else { Write-Host "No Osmium LAN firewall rules found. Run Enable-Osmium-LAN-Firewall.ps1 as Administrator." -ForegroundColor Red }

Write-Host "`n[Osmium process]" -ForegroundColor Yellow
Get-Process -Name Osmium -ErrorAction SilentlyContinue | Select-Object Id,Path | Format-Table -AutoSize

Write-Host "`nInterpretation:" -ForegroundColor Cyan
Write-Host "- Missing TCP 47992 listener: restart Osmium LAN Edition and check its logs."
Write-Host "- Public network profile: switch this trusted home/work LAN to Private before enabling the scoped firewall rule."
Write-Host "- Missing firewall rules: run Enable-Osmium-LAN-Firewall.ps1 as Administrator."
Write-Host "- Phone must be on the same LAN/subnet; guest Wi-Fi/AP isolation can block peer-to-peer traffic."
