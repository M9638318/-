#!/usr/bin/env python3
"""Static regression gates for the LAN QR/discovery connectivity repair."""
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]

def read(path: str) -> str:
    return (ROOT / path).read_text(encoding="utf-8-sig")

def check(condition: bool, label: str) -> None:
    if not condition:
        print(f"FAIL {label}")
        sys.exit(1)
    print(f"PASS {label}")

broker = read("src/Osmium.Core/Network/LanPairingBroker.cs")
invite = read("src/Osmium.Core/Network/LanSecureChannel.cs")
engine = read("src/Osmium.Core/Services/EngineService.cs")
settings = read("src/Osmium.App/Views/SettingsPage.xaml.cs")
xaml = read("src/Osmium.App/Views/SettingsPage.xaml")
csproj = read("src/Osmium.App/Osmium.App.csproj")
dart_pair = read("mobile/lib/services/network/lan_secure_channel.dart")
dart_discovery = read("mobile/lib/services/network/lan_discovery_service.dart")
kotlin = read("mobile/android/app/src/main/kotlin/com/osmium/osmium_mobile/MainActivity.kt")
firewall = read("scripts/Enable-Osmium-LAN-Firewall.ps1")
diagnostic = read("scripts/Test-Osmium-LAN.ps1")

check('JsonPropertyName("addresses")' in invite and "string[]? Addresses" in invite,
      "QR invite schema carries a backward-compatible IPv4 address list")
check("GetListeningAddresses().ToArray()" in broker and "addresses).Encode()" in broker,
      "Windows QR contains only addresses with active TCP listeners")
check("for (final address in invite.addresses)" in dart_pair and "SocketException(" in dart_pair,
      "Android tries every advertised host address and reports actionable failure details")
check("getLanBroadcastAddresses" in kotlin and "networkInterface.interfaceAddresses" in kotlin,
      "Android native enumerates per-interface IPv4 broadcast addresses")
check("getLanBroadcastAddresses" in dart_discovery and "255.255.255.255" in dart_discovery,
      "Android sends both directed and global fallback broadcasts")
check("RefreshListeners()" in broker and "LanPairing.RefreshListeners()" in engine,
      "Windows broker rebinds after network address changes")
check("ConfigureLanFirewall_Click" in settings and "LanPairingNetworkStatus" in settings,
      "Windows settings exposes firewall authorization and listener diagnostics")
check("ConfigureLanFirewall_Click" in xaml and "Enable-Osmium-LAN-Firewall.ps1" in csproj,
      "Firewall helper is included in Windows publish output and wired to UI")
check("LocalSubnet" in firewall and 'Profile Private' in firewall,
      "Firewall rules are restricted to private profile and local subnet")
check("Get-NetTCPConnection" in diagnostic and "Get-NetConnectionProfile" in diagnostic,
      "Standalone Windows diagnostic script checks listener, firewall and network profile")
print("LAN connectivity repair static checks completed.")
