#!/usr/bin/env python3
"""Static source/architecture gate for Osmium LAN Edition Phase 4."""
from pathlib import Path
import hashlib
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]


def read(rel: str) -> str:
    path = ROOT / rel
    if not path.is_file():
        raise AssertionError(f"missing file: {rel}")
    return path.read_text(encoding="utf-8")


def check(label: str, rel: str, *needles: str) -> None:
    content = read(rel)
    missing = [needle for needle in needles if needle not in content]
    if missing:
        raise AssertionError(f"{label}: missing {missing}")
    print(f"PASS  {label}")


def main() -> int:
    checks = [
        ("Windows P-256/HKDF/HMAC handshake", "src/Osmium.Core/Network/LanSecureChannel.cs",
         "ECCurve.NamedCurves.nistP256", "HKDF.DeriveKey", "HMACSHA256.HashData", "server_proof"),
        ("Dart P-256/HKDF/HMAC handshake", "mobile/lib/services/network/lan_secure_channel.dart",
         "Ecdh.p256", "Hkdf(hmac: Hmac.sha256()", "server_proof", "storage.saveLanPairingKey"),
        ("Windows AES-GCM ordered control frames", "src/Osmium.Core/Network/LanSecureChannel.cs",
         "new AesGcm", "seq != _receiveSequence", "BuildNonce"),
        ("Dart AES-GCM ordered control frames", "mobile/lib/services/network/lan_secure_channel.dart",
         "AesGcm.with256bits()", "sequence != _receiveSequence", "_sendPrefix"),
        ("Windows DPAPI key storage", "src/Osmium.Core/Network/LanPairingBroker.cs",
         "CryptProtectData", "CryptUnprotectData"),
        ("Windows listener limited to LAN interfaces", "src/Osmium.Core/Network/LanPairingBroker.cs",
         "GetLanAddresses()", "new TcpListener(address, PairingPort)", "IsPrivateOrLinkLocalAddress",
         "tailscale", "wireguard", "NetworkInterfaceType.Tunnel"),
        ("Windows pairing broker bounds concurrent handshakes and clients", "src/Osmium.Core/Network/LanPairingBroker.cs",
         "_handshakeGate = new(4, 4)", "_clients.Count >= 8", "WaitAsync(0)", "CancelAfter(TimeSpan.FromSeconds(30))"),
        ("Windows pairing requires an explicit local user approval", "src/Osmium.App/App.xaml.cs",
         "PairingApprovalRequested += ConfirmLanPairingAsync", "新的局域网设备配对请求", "允许配对", "拒绝"),
        ("Windows discovery excludes known VPN adapters", "src/Osmium.Core/Network/LanDiscoveryService.cs",
         "virtualAdapterMarkers", "tailscale", "wireguard", "NetworkInterfaceType.Tunnel"),
        ("Android pairing key buffers are zeroed after use", "mobile/lib/services/network/lan_secure_channel.dart",
         "existing.fillRange", "key.fillRange", "sharedBytes.fillRange", "authKey.fillRange"),
        ("Pairing invite reservation released after handshake", "src/Osmium.Core/Network/LanPairingBroker.cs",
         "ReleasePendingSecretUse();", "Consume the invite atomically"),
        ("LAN pairing broker retries after interface appears", "src/Osmium.Core/Services/EngineService.cs",
         "NetworkChange.NetworkAddressChanged += OnLanNetworkAddressChanged", "EnsureLanPairingBrokerAsync"),
        ("Pair revoke UI", "src/Osmium.App/Views/SettingsPage.xaml.cs",
         "RemovePairedDevice(deviceId)", "RevokeLanDevice_Click"),
        ("Windows LAN broker and signalling bypass", "src/Osmium.Core/Services/EngineService.cs",
         "LanPairing.StartAsync()", "SignalingClient.Start skipped.", "RunLanHostSessionAsync"),
        ("Windows native LAN video, authentication and host session", "src/Osmium.Core/Services/EngineService.cs",
         "Osmium_CreateLanTransport", "Osmium_ConnectPeerP2P", "Osmium_WaitClientAuthHost", "Osmium_StartHostSession",
         "RandomNumberGenerator.GetBytes(16)"),
        ("Windows native LAN audio path", "src/Osmium.Core/Services/EngineService.cs",
         "Osmium_AttachHostAudioTransport", "OSM2-AUDIO-KEY"),
        ("Windows remote input remains host-policy gated", "src/Osmium.Core/Services/EngineService.cs",
         "if (!settings.AllowRemoteControl)", "AllowInputControl = !viewOnly && settings.HostAllowInputControl ? 1 : 0"),
        ("Android native LAN video, auth and render path", "mobile/lib/services/session/remote_session_controller.dart",
         "_connectLan(SessionConnectRequest req)", "createLanTransport()", "authenticateClient(", "startSession(", "_setupRuntimePipelines()"),
        ("Android native audio path", "mobile/lib/services/session/remote_session_controller.dart",
         "deriveMediaAudioKey", "attachAudioTransport"),
        ("Android LAN session heartbeat and user retry path", "mobile/lib/services/session/remote_session_controller.dart",
         "Timer.periodic(const Duration(seconds: 5)", "session_ping", "_handleRemoteEnded", "局域网控制连接中断"),
        ("Android LAN AuxData features disabled rather than falsely advertised", "mobile/lib/services/session/remote_session_controller.dart",
         "final lanSession = _lanSecureConnection != null", "sharedClipboard: !lanSession", "局域网版暂未开放文件传输"),
        ("Android LAN-only startup / no cloud updates", "mobile/lib/state/app_controller.dart",
         "if (!OsmiumConstants.isLanOnlyBuild)", "OsmiumConstants.isLanOnlyBuild\n        ? null"),
        ("Android 7 minimum API", "mobile/android/app/build.gradle.kts", "minSdk = 24"),
        ("Android split ABI workflow", ".github/workflows/Build Mobile.yml",
         "armeabi-v7a android-arm", "arm64-v8a android-arm64", "x86_64 android-x64"),
        ("Windows/Android builds run Phase 4 gate", ".github/workflows/Build Mobile.yml",
         "python3 scripts/verify-lan-phase4.py"),
        ("Windows package build runs Phase 4 gate", ".github/workflows/Build and Package.yml",
         "python3 scripts/verify-lan-phase4.py"),
        ("Windows LAN-only native candidates", "native/osmium-engine/src/OsmiumTransport.cpp",
         "if (!probeStun)", 'candidate.type != "lan4"'),
        ("Android LAN-only native candidates", "mobile/android/app/src/main/cpp/MobileTransport.cpp",
         "if (!probeStun)", 'candidate.type != "lan4"'),
    ]
    try:
        for item in checks:
            check(*item)

        # Native UDP sequence counters must be recorded only after AEAD authentication.
        native_win = read("native/osmium-engine/src/OsmiumTransport.cpp")
        decrypt_pos = native_win.find("BCryptDecrypt(")
        replay_pos = native_win.find("RecordReceivedSequence(seq)", decrypt_pos)
        if decrypt_pos < 0 or replay_pos < decrypt_pos:
            raise AssertionError("Windows native replay counter is not applied after decryption")
        print("PASS  Windows native media replay check follows AEAD decrypt")
        native_android = read("mobile/android/app/src/main/cpp/MobileTransport.cpp")
        decrypt_pos = native_android.find("m_DecCtx.Decrypt(")
        replay_pos = native_android.find("RecordReceivedSequence(seq)", decrypt_pos)
        if decrypt_pos < 0 or replay_pos < decrypt_pos:
            raise AssertionError("Android native replay counter is not applied after decryption")
        print("PASS  Android native media replay check follows AEAD decrypt")

        # The host, not the client, generates the media token after the secure TCP handshake.
        host = read("src/Osmium.Core/Services/EngineService.cs")
        host_session = host[host.find("private async Task RunLanHostSessionAsync"):host.find("private static void ConfigureLanNativeTransport")]
        if "RandomNumberGenerator.GetBytes(16)" not in host_session or 'GetJsonString(request, "sessionToken")' in host_session:
            raise AssertionError("LAN media token must be generated by the authenticated host")
        client = read("mobile/lib/services/session/remote_session_controller.dart")
        session_start = client[client.find("'type': 'session_start'"):client.find("'type': 'session_start'") + 900]
        if "sessionToken" in session_start:
            raise AssertionError("Android must not select the host's LAN media token")
        print("PASS  Host-generated media token and client request")

        # Mac tree must remain byte-for-byte equal to the original Osmium archive.
        manifest = ROOT / "docs/PHASE4-MAC-UNCHANGED-SHA256.txt"
        if not manifest.is_file():
            raise AssertionError("missing Mac hash manifest")
        for line in manifest.read_text(encoding="utf-8").splitlines():
            if not line or line.startswith("#"):
                continue
            expected, rel = line.split("  ", 1)
            actual = hashlib.sha256((ROOT / rel).read_bytes()).hexdigest()
            if actual != expected:
                raise AssertionError(f"Mac file changed: {rel}")
        print("PASS  Mac source SHA-256 manifest")

        # Run deterministic reference vectors for HKDF/HMAC/AES-GCM and anti-tamper.
        subprocess.run([sys.executable, str(ROOT / "scripts/test-lan-crypto-vectors.py")], check=True)

        missing = [tool for tool in ("dotnet", "flutter", "dart")
                   if subprocess.run(["sh", "-lc", f"command -v {tool}"], capture_output=True).returncode != 0]
        if missing:
            print("SKIP  local SDK build: missing " + ", ".join(missing))
        print("PASS  Phase 4 static LAN path checks completed")
        return 0
    except Exception as exc:
        print(f"FAIL  {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
