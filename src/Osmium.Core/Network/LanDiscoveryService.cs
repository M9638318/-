using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace Osmium.Core.Network;

/// <summary>
/// IPv4 broadcast discovery for peers on the same LAN.
/// This service does not authenticate peers, open a session, or enable remote input.
/// </summary>
public sealed class LanDiscoveryService : IDisposable
{
    public const int DiscoveryPort = 47991;
    public const int ProtocolVersion = 1;
    public const string ProtocolName = "osmium-lan";

    private static readonly TimeSpan BroadcastInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PeerTtl = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private readonly Action<string>? _info;
    private readonly Action<string>? _warn;
    private readonly Dictionary<string, LanPeer> _peers = new(StringComparer.Ordinal);
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private string _deviceId;
    private string _deviceName;
    private string _platform;
    private string _role;
    private int _disposed;

    public event Action<IReadOnlyList<LanPeer>>? PeersChanged;

    public event Action<string>? Error;

    public LanDiscoveryService(
        string deviceId,
        string deviceName,
        string platform = "windows",
        string role = "both",
        Action<string>? info = null,
        Action<string>? warn = null)
    {
        _deviceId = NormalizeDeviceId(deviceId);
        _deviceName = NormalizeDeviceName(deviceName);
        _platform = NormalizePlatform(platform);
        _role = NormalizeRole(role);
        _info = info;
        _warn = warn;
    }

    public IReadOnlyList<LanPeer> Peers
    {
        get
        {
            lock (_gate)
            {
                return _peers.Values.OrderBy(p => p.DeviceName, StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }
    }

    public bool IsRunning => _udp is not null && _cts is not null && !_cts.IsCancellationRequested;

    public void UpdateIdentity(string deviceId, string deviceName)
    {
        lock (_gate)
        {
            _deviceId = NormalizeDeviceId(deviceId);
            _deviceName = NormalizeDeviceName(deviceName);
        }
    }

    public bool Start()
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        if (IsRunning) return true;

        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));

            var cts = new CancellationTokenSource();
            _udp = udp;
            _cts = cts;
            _ = ReceiveLoopAsync(udp, cts.Token);
            _ = BroadcastLoopAsync(udp, cts.Token);
            _info?.Invoke($"LAN discovery started on UDP {DiscoveryPort}");
            return true;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            _warn?.Invoke($"LAN discovery could not start: {ex.Message}");
            Error?.Invoke(ex.Message);
            _udp?.Dispose();
            _udp = null;
            _cts?.Dispose();
            _cts = null;
            return false;
        }
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                ProcessDatagram(result.Buffer, result.RemoteEndPoint.Address);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException ex) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _warn?.Invoke($"LAN discovery receive error: {ex.Message}");
            Error?.Invoke(ex.Message);
        }
    }

    private async Task BroadcastLoopAsync(UdpClient udp, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await BroadcastOnceAsync(udp, ct).ConfigureAwait(false);
                RemoveExpiredPeers();
                await Task.Delay(BroadcastInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException ex) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _warn?.Invoke($"LAN discovery broadcast error: {ex.Message}");
            Error?.Invoke(ex.Message);
        }
    }

    private async Task BroadcastOnceAsync(UdpClient udp, CancellationToken ct)
    {
        string deviceId;
        string deviceName;
        string platform;
        string role;
        lock (_gate)
        {
            deviceId = _deviceId;
            deviceName = _deviceName;
            platform = _platform;
            role = _role;
        }

        if (deviceId.Length < 6 || deviceName.Length == 0) return;

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            protocol = ProtocolName,
            version = ProtocolVersion,
            type = "announce",
            deviceId,
            deviceName,
            platform,
            role,
            sentAtUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        }, JsonOptions);

        if (payload.Length > 1200) return;

        foreach (IPAddress address in GetBroadcastAddresses())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await udp.SendAsync(payload, payload.Length, new IPEndPoint(address, DiscoveryPort)).ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                _warn?.Invoke($"LAN discovery send to {address} failed: {ex.Message}");
            }
        }
    }

    private void ProcessDatagram(byte[] buffer, IPAddress senderAddress)
    {
        if (buffer.Length is 0 or > 1200 || !IsPrivateOrLinkLocalIPv4(senderAddress)) return;

        try
        {
            using JsonDocument document = JsonDocument.Parse(buffer);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!ReadString(root, "protocol", out string protocol) || protocol != ProtocolName) return;
            if (!root.TryGetProperty("version", out JsonElement versionElement) ||
                !versionElement.TryGetInt32(out int version) || version != ProtocolVersion) return;
            if (!ReadString(root, "type", out string type) || type != "announce") return;
            if (!ReadString(root, "deviceId", out string deviceId)) return;
            if (!ReadString(root, "deviceName", out string deviceName)) return;
            if (!ReadString(root, "platform", out string platform)) return;
            if (!ReadString(root, "role", out string role)) return;

            deviceId = NormalizeDeviceId(deviceId);
            deviceName = NormalizeDeviceName(deviceName);
            platform = NormalizePlatform(platform);
            role = NormalizeRole(role);
            if (deviceId.Length < 6 || deviceName.Length == 0 || platform.Length == 0) return;

            lock (_gate)
            {
                if (string.Equals(deviceId, _deviceId, StringComparison.Ordinal)) return;
                _peers[deviceId] = new LanPeer(
                    deviceId,
                    deviceName,
                    platform,
                    role,
                    senderAddress,
                    DateTimeOffset.UtcNow,
                    version);
            }
            RaisePeersChanged();
        }
        catch (JsonException)
        {
            // Malformed LAN broadcasts are ignored; they are untrusted input.
        }
        catch (InvalidOperationException)
        {
            // Invalid JSON property access is ignored.
        }
    }

    private void RemoveExpiredPeers()
    {
        bool changed = false;
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - PeerTtl;
        lock (_gate)
        {
            string[] stale = _peers.Where(pair => pair.Value.LastSeenUtc < cutoff)
                .Select(pair => pair.Key).ToArray();
            foreach (string id in stale)
            {
                changed |= _peers.Remove(id);
            }
        }
        if (changed) RaisePeersChanged();
    }

    private void RaisePeersChanged()
    {
        IReadOnlyList<LanPeer> snapshot = Peers;
        PeersChanged?.Invoke(snapshot);
    }

    private static IEnumerable<IPAddress> GetBroadcastAddresses()
    {
        var addresses = new HashSet<IPAddress>();
        string[] virtualAdapterMarkers = { "tailscale", "wireguard", "wintun", "zerotier", "easytier", "nebula", "headscale" };
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp) continue;
                string adapterText = $"{nic.Name} {nic.Description}";
                string interfaceName = nic.Name.Trim();
                bool virtualName = new[] { "tun", "utun", "tap", "wg", "tailscale", "zerotier", "zt", "easytier", "nebula", "headscale" }
                    .Any(prefix => interfaceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (virtualName || virtualAdapterMarkers.Any(marker => adapterText.Contains(marker, StringComparison.OrdinalIgnoreCase))) continue;

                foreach (UnicastIPAddressInformation unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    IPAddress ip = unicast.Address;
                    IPAddress? mask = unicast.IPv4Mask;
                    if (ip.AddressFamily != AddressFamily.InterNetwork || mask is null ||
                        !IsPrivateOrLinkLocalIPv4(ip)) continue;

                    byte[] ipBytes = ip.GetAddressBytes();
                    byte[] maskBytes = mask.GetAddressBytes();
                    byte[] broadcastBytes = new byte[4];
                    for (int i = 0; i < 4; i++)
                    {
                        broadcastBytes[i] = (byte)(ipBytes[i] | (byte)~maskBytes[i]);
                    }
                    addresses.Add(new IPAddress(broadcastBytes));
                }
            }
        }
        catch (NetworkInformationException) { }
        return addresses;
    }

    public static bool IsPrivateOrLinkLocalAddress(IPAddress address) => IsPrivateOrLinkLocalIPv4(address);

    private static bool IsPrivateOrLinkLocalIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 ||
               (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
               (b[0] == 192 && b[1] == 168) ||
               (b[0] == 169 && b[1] == 254);
    }

    private static bool ReadString(JsonElement root, string property, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(property, out JsonElement element) || element.ValueKind != JsonValueKind.String)
            return false;
        value = element.GetString() ?? string.Empty;
        return true;
    }

    private static string NormalizeDeviceId(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string normalized = new(value.Trim().Where(char.IsLetterOrDigit).Take(64).ToArray());
        return normalized.Length >= 6 ? normalized : string.Empty;
    }

    private static string NormalizeDeviceName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string normalized = value.Trim();
        return normalized.Length > 64 ? normalized[..64] : normalized;
    }

    private static string NormalizePlatform(string value)
        => value is "windows" or "android" ? value : string.Empty;

    private static string NormalizeRole(string value)
        => value is "host" or "client" or "both" ? value : "both";

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        CancellationTokenSource? cts = Interlocked.Exchange(ref _cts, null);
        UdpClient? udp = Interlocked.Exchange(ref _udp, null);
        try { cts?.Cancel(); } catch { }
        try { udp?.Close(); } catch { }
        try { udp?.Dispose(); } catch { }
        cts?.Dispose();

        lock (_gate) _peers.Clear();
    }
}
