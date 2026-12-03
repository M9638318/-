#!/usr/bin/env python3
"""Static guard checks for the Osmium LAN Edition branch."""
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
checks = {
    "Windows edition switch": ("src/Osmium.Core/Models/OsmiumEditionMode.cs", "public const bool IsLanOnly = true;"),
    "Windows HTTP hard block": ("src/Osmium.Core/Services/AccountService.cs", "new LanOnlyHttpMessageHandler()"),
    "Windows signaling start guard": ("src/Osmium.Core/Network/SignalingClient.cs", "if (OsmiumEditionMode.IsLanOnly)"),
    "Windows engine signaling bypass": ("src/Osmium.Core/Services/EngineService.cs", "SignalingClient.Start skipped."),
    "Windows account startup guard": ("src/Osmium.Core/Services/AccountService.cs", "if (OsmiumEditionMode.IsLanOnly || !IsLoggedIn) return;"),
    "Windows legacy cloud coordinator is bypassed": ("src/Osmium.Core/Services/EngineService.cs", "if (OsmiumEditionMode.IsLanOnly)"),
    "Windows updater disabled": ("src/Osmium.App/App.Updates.cs", "if (OsmiumEditionMode.IsLanOnly) return;"),
    "Windows external links disabled": ("src/Osmium.App/Views/SettingsPage.xaml.cs", "纯局域网版本不会打开外部网站。"),
    "Android edition switch": ("mobile/lib/core/constants/osmium_constants.dart", "static const bool isLanOnlyBuild = true;"),
    "Android account HTTP interceptor": ("mobile/lib/services/account/account_service.dart", "Cloud account services are disabled in Osmium LAN Edition."),
    "Android signaling guard": ("mobile/lib/services/signaling/signaling_client.dart", "if (OsmiumConstants.isLanOnlyBuild) return;"),
    "Android LAN native session path": ("mobile/lib/services/session/remote_session_controller.dart", "Future<void> _connectLan(SessionConnectRequest req) async"),
    "Android signaling startup skipped": ("mobile/lib/state/app_controller.dart", "if (!OsmiumConstants.isLanOnlyBuild)"),
    "Android updater disabled": ("mobile/lib/services/update/android_update_service.dart", "if (OsmiumConstants.isLanOnlyBuild) return null;"),
    "Android login UI replaced in LAN mode": ("mobile/lib/ui/me/me_tab.dart", "_buildLanEditionCard()"),
}
failed = False
for label, (relative, needle) in checks.items():
    path = ROOT / relative
    ok = path.is_file() and needle in path.read_text(encoding="utf-8")
    print(("PASS" if ok else "FAIL") + "  " + label)
    failed |= not ok
# Cloud URLs may remain as inert legacy constants. This guard verifies the app startup,
# account HTTP, signaling and remote-session entry points fail closed in this build.
# It is a source guard, not a packet-capture or runtime integration test.
if failed:
    sys.exit(1)
print("All LAN-only source guards are present.")
