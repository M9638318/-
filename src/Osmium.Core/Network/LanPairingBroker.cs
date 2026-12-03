using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Osmium.Core.Network;

public sealed class LanSecureConnection : IAsyncDisposable
{
    internal LanSecureConnection(TcpClient tcp, LanHandshakeResult handshake)
    {
        Tcp = tcp;
        Handshake = handshake;
    }

    public TcpClient Tcp { get; }
    public LanHandshakeResult Handshake { get; }
    public LanSecureChannel Channel => Handshake.Channel;
    public string PeerDeviceId => Handshake.PeerDeviceId;
    public string PeerDeviceName => Handshake.PeerDeviceName;
    public ValueTask DisposeAsync()
    {
        Tcp.Dispose();
        CryptographicOperations.ZeroMemory(Handshake.PairKey);
        CryptographicOperations.ZeroMemory(Handshake.SessionKey);
        return Channel.DisposeAsync();
    }
}

/// <summary>
/// Windows-side local pairing listener. It never listens on a public-facing cloud service.
/// First pairing requires the current 256-bit one-time invite and explicit UI approval.
/// Paired reconnects use a pinned per-device key and a fresh P-256 ECDH exchange.
/// </summary>
public sealed class LanPairingBroker : IAsyncDisposable
{
    public const int PairingPort = 47992;
    private readonly string _deviceId;
    private readonly string _deviceName;
    private readonly LanPairingKeyStore _keyStore;
    private readonly Action<string>? _log;
    private readonly ConcurrentDictionary<string, Task> _clients = new(StringComparer.Ordinal);
    private readonly List<TcpListener> _listeners = new();
    private readonly object _listenerSync = new();
    private readonly SemaphoreSlim _handshakeGate = new(4, 4);
    private CancellationTokenSource? _cts;
    private byte[]? _pendingSecret;
    private long _pendingExpiry;
    private bool _pendingInUse;
    private int _started;

    public event Func<LanPairingRequest, Task<bool>>? PairingApprovalRequested;
    public event Func<LanSecureConnection, Task>? SecurePeerConnected;
    public event Action<string>? DevicePaired;
    public event Action<string>? Error;

    public LanPairingBroker(string deviceId, string deviceName, string dataDirectory, Action<string>? log = null)
    {
        _deviceId = NormalizeId(deviceId);
        _deviceName = string.IsNullOrWhiteSpace(deviceName) ? "Osmium Windows" : deviceName.Trim();
        _keyStore = new LanPairingKeyStore(Path.Combine(dataDirectory, "lan-paired-devices.dat"));
        _log = log;
    }

    public bool IsRunning => Volatile.Read(ref _started) != 0;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_listenerSync)
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return Task.CompletedTask;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try
            {
                BindLanListeners(_cts.Token);
                _log?.Invoke($"LAN secure pairing broker listening on {_listeners.Count} private IPv4 interface(s), TCP {PairingPort}");
                return Task.CompletedTask;
            }
            catch
            {
                Interlocked.Exchange(ref _started, 0);
                foreach (var listener in _listeners) listener.Stop();
                _listeners.Clear();
                _cts.Dispose();
                _cts = null;
                throw;
            }
        }
    }

    /// <summary>Rebinds the broker after DHCP/Wi-Fi roaming changes the local IPv4 interfaces.</summary>
    public bool RefreshListeners()
    {
        if (!IsRunning || _cts == null || _cts.IsCancellationRequested) return false;
        lock (_listenerSync)
        {
            if (!IsRunning || _cts == null || _cts.IsCancellationRequested) return false;
            foreach (var listener in _listeners) listener.Stop();
            _listeners.Clear();
            ClearPendingSecret();
            try
            {
                BindLanListeners(_cts.Token);
                _log?.Invoke($"LAN pairing listeners refreshed: {string.Join(", ", _listeners.Select(x => ((IPEndPoint)x.LocalEndpoint).Address))}");
                return true;
            }
            catch (Exception ex)
            {
                _log?.Invoke($"LAN pairing listener refresh failed: {ex.Message}");
                return false;
            }
        }
    }

    private void BindLanListeners(CancellationToken ct)
    {
        // Bind every physical/private IPv4 address. The QR invitation carries
        // every successfully bound address and Android tries each one.
        foreach (IPAddress address in GetLanAddresses())
        {
            try
            {
                var listener = new TcpListener(address, PairingPort);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start(16);
                _listeners.Add(listener);
                _ = AcceptLoopAsync(listener, ct);
            }
            catch (SocketException ex)
            {
                _log?.Invoke($"LAN pairing bind skipped on {address}: {ex.SocketErrorCode}");
            }
        }
        if (_listeners.Count == 0)
            throw new InvalidOperationException("没有可监听的局域网 IPv4 地址，LAN 配对服务无法启动；请检查 Wi-Fi/以太网地址和 TCP 47992 端口占用");
    }

    public string CreatePairingInvite()
    {
        if (!IsRunning) throw new InvalidOperationException("局域网配对服务尚未启动");
        string[] addresses = GetListeningAddresses().ToArray();
        if (addresses.Length == 0)
            throw new InvalidOperationException("没有正在监听的局域网 IPv4 地址；请检查网络连接和 TCP 47992 端口");
        IPAddress address = IPAddress.Parse(addresses[0]);
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        lock (this)
        {
            if (_pendingSecret != null) CryptographicOperations.ZeroMemory(_pendingSecret);
            _pendingSecret = secret;
            _pendingExpiry = DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeMilliseconds();
            _pendingInUse = false;
        }
        string secretText = Convert.ToBase64String(secret).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new LanPairingInvite(1, _deviceId, _deviceName, address.ToString(), PairingPort,
            secretText, _pendingExpiry, addresses).Encode();
    }

    public IReadOnlyList<string> GetPairedDeviceIds() => _keyStore.GetIds();

    public IReadOnlyList<string> GetListeningAddresses()
    {
        lock (_listenerSync)
        {
            return _listeners
                .Select(listener => listener.LocalEndpoint as IPEndPoint)
                .Where(endpoint => endpoint != null)
                .Select(endpoint => endpoint!.Address.ToString())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
    }

    public void RemovePairedDevice(string deviceId) => _keyStore.Remove(NormalizeId(deviceId));

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Error?.Invoke(ex.Message); continue; }
            tcp.NoDelay = true;
            tcp.ReceiveTimeout = 15000;
            tcp.SendTimeout = 15000;
            if (_clients.Count >= 8)
            {
                tcp.Dispose();
                continue;
            }
            string taskId = Guid.NewGuid().ToString("N");
            Task task = HandleClientAsync(tcp, ct);
            _clients[taskId] = task;
            _ = task.ContinueWith(completed => _clients.TryRemove(taskId, out var ignored), TaskScheduler.Default);
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        byte[]? pending = null;
        bool handshakeSlotHeld = false;
        try
        {
            if (!await _handshakeGate.WaitAsync(0).ConfigureAwait(false))
            {
                tcp.Dispose();
                return;
            }
            handshakeSlotHeld = true;
            pending = GetPendingSecret();
            using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            LanHandshakeResult handshake = await LanSecureHandshake.AcceptAsync(tcp, _deviceId, _deviceName,
                _keyStore.Get, pending, pending != null, ApprovePairingAsync, handshakeTimeout.Token).ConfigureAwait(false);
            _handshakeGate.Release();
            handshakeSlotHeld = false;
            // The one-time invite is reserved only during the handshake. Do not hold
            // that reservation for the lifetime of an established paired session.
            if (pending != null)
            {
                CryptographicOperations.ZeroMemory(pending);
                pending = null;
                // Consume the invite atomically before another connection can reserve it.
                if (handshake.IsNewPairing) ClearPendingSecret();
                else ReleasePendingSecretUse();
            }
            if (handshake.IsNewPairing)
            {
                _keyStore.Set(handshake.PeerDeviceId, handshake.PairKey);
                try { DevicePaired?.Invoke(handshake.PeerDeviceId); }
                catch (Exception eventError) { _log?.Invoke($"LAN pairing UI notification failed: {eventError.Message}"); }
                _log?.Invoke($"LAN device paired: {handshake.PeerDeviceName} ({handshake.PeerDeviceId})");
            }
            else _log?.Invoke($"LAN paired device reconnected: {handshake.PeerDeviceName}");

            var secure = new LanSecureConnection(tcp, handshake);
            var handlers = SecurePeerConnected;
            if (handlers == null)
            {
                await secure.DisposeAsync().ConfigureAwait(false);
                return;
            }
            foreach (Func<LanSecureConnection, Task> handler in handlers.GetInvocationList())
                await handler(secure).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"LAN peer rejected/disconnected: {ex.Message}");
            tcp.Dispose();
        }
        finally
        {
            if (handshakeSlotHeld) _handshakeGate.Release();
            if (pending != null)
            {
                CryptographicOperations.ZeroMemory(pending);
                ReleasePendingSecretUse();
            }
            if (pendingSecretExpired()) ClearPendingSecret();
        }

        bool pendingSecretExpired() => _pendingExpiry < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    private async Task<bool> ApprovePairingAsync(LanPairingRequest request)
    {
        var handlers = PairingApprovalRequested;
        if (handlers == null) return false;
        foreach (Func<LanPairingRequest, Task<bool>> handler in handlers.GetInvocationList())
        {
            if (await handler(request).ConfigureAwait(false)) return true;
        }
        return false;
    }

    private byte[]? GetPendingSecret()
    {
        lock (this)
        {
            if (_pendingSecret == null || _pendingInUse || _pendingExpiry < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return null;
            _pendingInUse = true;
            return (byte[])_pendingSecret.Clone();
        }
    }

    private void ReleasePendingSecretUse()
    {
        lock (this) _pendingInUse = false;
    }

    private void ClearPendingSecret()
    {
        lock (this)
        {
            if (_pendingSecret != null) CryptographicOperations.ZeroMemory(_pendingSecret);
            _pendingSecret = null;
            _pendingExpiry = 0;
            _pendingInUse = false;
        }
    }

    private static IReadOnlyList<IPAddress> GetLanAddresses()
    {
        var candidates = new List<(int Rank, string IfName, IPAddress Address)>();
        string[] virtualAdapterMarkers = { "tailscale", "wireguard", "wintun", "zerotier", "easytier", "nebula", "headscale" };
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up ||
                ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
                continue;
            string adapterText = $"{ni.Name} {ni.Description}";
            string interfaceName = ni.Name.Trim();
            bool virtualName = new[] { "tun", "utun", "tap", "wg", "tailscale", "zerotier", "zt", "easytier", "nebula", "headscale" }
                .Any(prefix => interfaceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (virtualName || virtualAdapterMarkers.Any(marker => adapterText.Contains(marker, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    var ip = ua.Address;
                    if (ip.AddressFamily != AddressFamily.InterNetwork || !LanDiscoveryService.IsPrivateOrLinkLocalAddress(ip)) continue;
                    byte[] b = ip.GetAddressBytes();
                    int rank = b[0] == 192 && b[1] == 168 ? 0 : b[0] == 10 ? 1 : b[0] == 172 ? 2 : 3;
                    candidates.Add((rank, ni.Name, ip));
                }
            }
            catch (NetworkInformationException) { }
        }
        return candidates.OrderBy(x => x.Rank).ThenBy(x => x.IfName, StringComparer.Ordinal)
            .Select(x => x.Address).Distinct().ToArray();
    }

    private static string NormalizeId(string value) => new((value ?? "").Where(char.IsAsciiLetterOrDigit).Take(64).ToArray());

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _started, 0) == 0) return;
        _cts?.Cancel();
        lock (_listenerSync)
        {
            foreach (var listener in _listeners) listener.Stop();
            _listeners.Clear();
        }
        ClearPendingSecret();
        try { await Task.WhenAll(_clients.Values).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch { }
        _cts?.Dispose();
        _cts = null;
    }
}

/// <summary>Per-user DPAPI-protected store of long-term pair keys.</summary>
internal sealed class LanPairingKeyStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, string> _keys = new(StringComparer.Ordinal);

    public LanPairingKeyStore(string path)
    {
        _path = path;
        Load();
    }

    public byte[]? Get(string id)
    {
        lock (_gate)
        {
            return _keys.TryGetValue(id, out string? value) ? Convert.FromBase64String(value) : null;
        }
    }

    public IReadOnlyList<string> GetIds()
    {
        lock (_gate) return _keys.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
    }

    public void Set(string id, byte[] key)
    {
        if (key.Length != 32) throw new ArgumentException("Pair key must be 32 bytes", nameof(key));
        lock (_gate)
        {
            _keys[id] = Convert.ToBase64String(key);
            Save();
        }
    }

    public void Remove(string id)
    {
        lock (_gate) { if (_keys.Remove(id)) Save(); }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            byte[] encrypted = File.ReadAllBytes(_path);
            byte[] plain = Dpapi.Unprotect(encrypted);
            try { _keys = JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? new(StringComparer.Ordinal); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch { _keys = new(StringComparer.Ordinal); }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(_keys);
        byte[] encrypted = Dpapi.Protect(plain);
        string temp = _path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, _path, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            CryptographicOperations.ZeroMemory(encrypted);
            try { File.Delete(temp); } catch { }
        }
    }

    private static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential)] private struct DataBlob { public int Size; public IntPtr Data; }
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy, IntPtr reserved,
            IntPtr prompt, int flags, out DataBlob output);
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy, IntPtr reserved,
            IntPtr prompt, int flags, out DataBlob output);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

        public static byte[] Protect(byte[] bytes) => Transform(bytes, true);
        public static byte[] Unprotect(byte[] bytes) => Transform(bytes, false);
        private static byte[] Transform(byte[] bytes, bool protect)
        {
            IntPtr inputPtr = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, inputPtr, bytes.Length);
                var input = new DataBlob { Size = bytes.Length, Data = inputPtr };
                DataBlob output;
                bool ok = protect
                    ? CryptProtectData(ref input, "Osmium LAN pairing keys", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output)
                    : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output);
                if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    byte[] result = new byte[output.Size];
                    Marshal.Copy(output.Data, result, 0, output.Size);
                    return result;
                }
                finally { if (output.Data != IntPtr.Zero) LocalFree(output.Data); }
            }
            finally
            {
                try { Marshal.Copy(new byte[bytes.Length], 0, inputPtr, bytes.Length); } catch { }
                Marshal.FreeHGlobal(inputPtr);
            }
        }
    }
}
