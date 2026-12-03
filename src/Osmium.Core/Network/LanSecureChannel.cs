using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Osmium.Core.Network;

/// <summary>Versioned one-time pairing invitation. The 256-bit secret is never sent on the wire.</summary>
public sealed record LanPairingInvite(int Version, string HostDeviceId, string HostName, string Address, int Port,
    string SecretBase64Url, long ExpiresAtUnixMs, [property: JsonPropertyName("addresses")] string[]? Addresses = null)
{
    public string Encode()
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return "OSMIUM-LAN1:" + Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static LanPairingInvite Decode(string value)
    {
        const string prefix = "OSMIUM-LAN1:";
        if (string.IsNullOrWhiteSpace(value) || !value.StartsWith(prefix, StringComparison.Ordinal))
            throw new FormatException("不是有效的 Osmium LAN 配对邀请");
        string b64 = value[prefix.Length..].Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight((b64.Length + 3) / 4 * 4, '=');
        var invite = JsonSerializer.Deserialize<LanPairingInvite>(Convert.FromBase64String(b64),
                         new JsonSerializerOptions(JsonSerializerDefaults.Web))
                     ?? throw new FormatException("配对邀请内容为空");
        if (invite.Version != 1 || invite.Port is < 1024 or > 65535 ||
            invite.ExpiresAtUnixMs < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() ||
            invite.ExpiresAtUnixMs > DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds())
            throw new FormatException("配对邀请已过期或版本不受支持");
        if (!System.Net.IPAddress.TryParse(invite.Address, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            !LanDiscoveryService.IsPrivateOrLinkLocalAddress(ip))
            throw new FormatException("邀请中的地址不是有效的局域网 IPv4 地址");
        byte[] secret = invite.GetSecret();
        try
        {
            if (secret.Length != 32) throw new FormatException("配对密钥长度无效");
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
        return invite;
    }

    internal byte[] GetSecret()
    {
        string b64 = SecretBase64Url.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(FixBase64(b64));
    }

    private static string FixBase64(string value) => value.PadRight((value.Length + 3) / 4 * 4, '=');
}

public sealed record LanPairingRequest(string DeviceId, string DeviceName, string Address, bool IsNewPairing);

/// <summary>
/// Length-framed AES-256-GCM channel with independent directional keys and strict monotonic sequence numbers.
/// A packet is rejected unless its sequence is exactly the next expected value.
/// </summary>
public sealed class LanSecureChannel : IAsyncDisposable
{
    private const int MaxFrameBytes = 1024 * 1024;
    private readonly NetworkStream _stream;
    private readonly AesGcm _sendAes;
    private readonly AesGcm _receiveAes;
    private readonly byte[] _sendPrefix;
    private readonly byte[] _receivePrefix;
    private ulong _sendSequence = 1;
    private ulong _receiveSequence = 1;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _receiveLock = new(1, 1);
    private bool _disposed;

    internal LanSecureChannel(NetworkStream stream, byte[] sendKey, byte[] receiveKey,
        bool isClient)
    {
        _stream = stream;
        _sendAes = new AesGcm(sendKey, 16);
        _receiveAes = new AesGcm(receiveKey, 16);
        _sendPrefix = Encoding.ASCII.GetBytes(isClient ? "C2H1" : "H2C1");
        _receivePrefix = Encoding.ASCII.GetBytes(isClient ? "H2C1" : "C2H1");
        CryptographicOperations.ZeroMemory(sendKey);
        CryptographicOperations.ZeroMemory(receiveKey);
    }

    public async Task SendJsonAsync<T>(T value, CancellationToken ct = default)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(value);
        if (plain.Length > MaxFrameBytes - 24) throw new InvalidDataException("LAN 消息过大");
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            ulong seq = _sendSequence++;
            if (seq == 0) throw new CryptographicException("LAN send sequence exhausted");
            byte[] seqBytes = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(seqBytes, seq);
            byte[] nonce = BuildNonce(_sendPrefix, seq);
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[16];
            byte[] aad = new byte[12];
            Buffer.BlockCopy(_sendPrefix, 0, aad, 0, 4);
            Buffer.BlockCopy(seqBytes, 0, aad, 4, 8);
            _sendAes.Encrypt(nonce, plain, cipher, tag, aad);
            int payloadLen = 8 + cipher.Length + tag.Length;
            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, payloadLen);
            await _stream.WriteAsync(header, ct).ConfigureAwait(false);
            await _stream.WriteAsync(seqBytes, ct).ConfigureAwait(false);
            await _stream.WriteAsync(cipher, ct).ConfigureAwait(false);
            await _stream.WriteAsync(tag, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
            CryptographicOperations.ZeroMemory(plain);
            CryptographicOperations.ZeroMemory(cipher);
        }
        finally { _sendLock.Release(); }
    }

    public async Task<JsonDocument> ReceiveJsonAsync(CancellationToken ct = default)
    {
        await _receiveLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            byte[] header = new byte[4];
            await ReadExactlyAsync(_stream, header, ct).ConfigureAwait(false);
            int frameLen = BinaryPrimitives.ReadInt32BigEndian(header);
            if (frameLen is < 24 or > MaxFrameBytes) throw new InvalidDataException("LAN 密文帧长度无效");
            byte[] frame = new byte[frameLen];
            await ReadExactlyAsync(_stream, frame, ct).ConfigureAwait(false);
            ulong seq = BinaryPrimitives.ReadUInt64BigEndian(frame.AsSpan(0, 8));
            if (seq != _receiveSequence || seq == 0)
                throw new CryptographicException("LAN replay/out-of-order frame rejected");
            byte[] nonce = BuildNonce(_receivePrefix, seq);
            byte[] aad = new byte[12];
            Buffer.BlockCopy(_receivePrefix, 0, aad, 0, 4);
            Buffer.BlockCopy(frame, 0, aad, 4, 8);
            int cipherLen = frameLen - 24;
            byte[] plain = new byte[cipherLen];
            _receiveAes.Decrypt(nonce, frame.AsSpan(8, cipherLen), frame.AsSpan(8 + cipherLen, 16), plain, aad);
            _receiveSequence++;
            return JsonDocument.Parse(plain);
        }
        finally { _receiveLock.Release(); }
    }

    private static byte[] BuildNonce(byte[] prefix, ulong sequence)
    {
        byte[] nonce = new byte[12];
        Buffer.BlockCopy(prefix, 0, nonce, 0, 4);
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), sequence);
        return nonce;
    }

    internal static async Task WritePlainJsonAsync(NetworkStream stream, object value, CancellationToken ct)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value);
        if (payload.Length is 0 or > 16384) throw new InvalidDataException("LAN 握手消息无效");
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    internal static async Task<JsonDocument> ReadPlainJsonAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await ReadExactlyAsync(stream, header, ct).ConfigureAwait(false);
        int len = BinaryPrimitives.ReadInt32BigEndian(header);
        if (len is < 2 or > 16384) throw new InvalidDataException("LAN 握手长度无效");
        byte[] payload = new byte[len];
        await ReadExactlyAsync(stream, payload, ct).ConfigureAwait(false);
        return JsonDocument.Parse(payload);
    }

    internal static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[offset..], ct).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("LAN peer closed the connection");
            offset += read;
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(LanSecureChannel));
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        _sendAes.Dispose();
        _receiveAes.Dispose();
        _sendLock.Dispose();
        _receiveLock.Dispose();
        return ValueTask.CompletedTask;
    }
}

public sealed record LanHandshakeResult(LanSecureChannel Channel, byte[] PairKey, byte[] SessionKey,
    string PeerDeviceId, string PeerDeviceName, bool IsNewPairing);

public static class LanSecureHandshake
{
    private static readonly byte[] PairSaltInfo = Encoding.UTF8.GetBytes("osmium-lan-pair-key-v1");
    private static readonly byte[] SessionInfo = Encoding.UTF8.GetBytes("osmium-lan-session-key-v1");

    public static async Task<LanHandshakeResult> AcceptAsync(TcpClient tcp, string hostId, string hostName,
        Func<string, byte[]?> getPairedKey, byte[]? pendingPairSecret, bool allowPairing,
        Func<LanPairingRequest, Task<bool>>? approvePairing, CancellationToken ct)
    {
        NetworkStream stream = tcp.GetStream();
        using JsonDocument helloDoc = await LanSecureChannel.ReadPlainJsonAsync(stream, ct).ConfigureAwait(false);
        JsonElement hello = helloDoc.RootElement;
        if (GetString(hello, "type") != "client_hello" || GetInt(hello, "v") != 1) throw new CryptographicException("Invalid LAN client hello");
        string clientId = NormalizeId(GetString(hello, "device_id"));
        string clientName = GetString(hello, "device_name");
        byte[] clientPub = Convert.FromBase64String(GetString(hello, "pub"));
        byte[] clientNonce = Convert.FromBase64String(GetString(hello, "nonce"));
        bool pairMode = GetString(hello, "mode") == "pair";
        if (clientId.Length < 6 || clientPub.Length != 65 || clientPub[0] != 4 || clientNonce.Length != 32)
            throw new CryptographicException("Malformed LAN client hello");

        byte[]? pairKey = pairMode ? null : getPairedKey(clientId);
        if (pairMode && (!allowPairing || pendingPairSecret is not { Length: 32 }))
            throw new CryptographicException("No active one-time pairing invitation");
        if (!pairMode && pairKey is not { Length: 32 }) throw new CryptographicException("This device is not paired");

        using ECDiffieHellman local = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] serverPub = ExportRawPublic(local);
        byte[] serverNonce = RandomNumberGenerator.GetBytes(32);
        await LanSecureChannel.WritePlainJsonAsync(stream, new
        {
            v = 1, type = "server_hello", device_id = hostId, device_name = hostName,
            pub = Convert.ToBase64String(serverPub), nonce = Convert.ToBase64String(serverNonce)
        }, ct).ConfigureAwait(false);

        byte[] shared = DeriveRawSecret(local, clientPub);
        byte[] salt = Concat(pairMode ? pendingPairSecret! : pairKey!, clientNonce, serverNonce);
        string ids = clientId + "|" + hostId;
        byte[] authKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, salt,
            Encoding.UTF8.GetBytes((pairMode ? "osmium-lan-pair-auth-v1|" : "osmium-lan-session-auth-v1|") + ids));
        string transcript = MakeTranscript(clientId, hostId, clientNonce, serverNonce, clientPub, serverPub);
        using JsonDocument proofDoc = await LanSecureChannel.ReadPlainJsonAsync(stream, ct).ConfigureAwait(false);
        byte[] clientProof = Convert.FromBase64String(GetString(proofDoc.RootElement, "proof"));
        byte[] expectedClientProof = HMACSHA256.HashData(authKey, Encoding.UTF8.GetBytes(transcript + "|client"));
        if (!CryptographicOperations.FixedTimeEquals(clientProof, expectedClientProof))
            throw new CryptographicException("LAN client proof rejected");
        if (pairMode)
        {
            bool approved = approvePairing != null && await approvePairing(new LanPairingRequest(clientId, clientName,
                tcp.Client.RemoteEndPoint?.ToString() ?? "", true)).ConfigureAwait(false);
            if (!approved) throw new UnauthorizedAccessException("Pairing was declined on the host");
            pairKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, salt, PairSaltInfo);
        }

        byte[] serverProof = HMACSHA256.HashData(authKey, Encoding.UTF8.GetBytes(transcript + "|server"));
        await LanSecureChannel.WritePlainJsonAsync(stream, new { v = 1, type = "server_proof", proof = Convert.ToBase64String(serverProof) }, ct)
            .ConfigureAwait(false);

        byte[] sessionKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32,
            Concat(pairKey!, clientNonce, serverNonce), SessionInfo);
        var channel = CreateChannel(stream, sessionKey, isClient: false);
        CryptographicOperations.ZeroMemory(shared);
        CryptographicOperations.ZeroMemory(authKey);
        CryptographicOperations.ZeroMemory(salt);
        return new LanHandshakeResult(channel, pairKey!, sessionKey, clientId, clientName, pairMode);
    }

    public static async Task<LanHandshakeResult> ConnectAsync(TcpClient tcp, string clientId, string clientName,
        string hostId, byte[]? existingPairKey, byte[]? pairingSecret, CancellationToken ct)
    {
        NetworkStream stream = tcp.GetStream();
        bool pairMode = existingPairKey == null;
        if (pairMode && pairingSecret is not { Length: 32 }) throw new ArgumentException("Pairing secret must be 32 bytes");
        using ECDiffieHellman local = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] clientPub = ExportRawPublic(local);
        byte[] clientNonce = RandomNumberGenerator.GetBytes(32);
        await LanSecureChannel.WritePlainJsonAsync(stream, new
        {
            v = 1, type = "client_hello", mode = pairMode ? "pair" : "paired", device_id = clientId,
            device_name = clientName, pub = Convert.ToBase64String(clientPub), nonce = Convert.ToBase64String(clientNonce)
        }, ct).ConfigureAwait(false);

        using JsonDocument serverDoc = await LanSecureChannel.ReadPlainJsonAsync(stream, ct).ConfigureAwait(false);
        JsonElement server = serverDoc.RootElement;
        if (GetString(server, "type") != "server_hello" || GetInt(server, "v") != 1 || GetString(server, "device_id") != hostId)
            throw new CryptographicException("LAN host identity mismatch");
        byte[] serverPub = Convert.FromBase64String(GetString(server, "pub"));
        byte[] serverNonce = Convert.FromBase64String(GetString(server, "nonce"));
        if (serverPub.Length != 65 || serverPub[0] != 4 || serverNonce.Length != 32)
            throw new CryptographicException("Malformed LAN host hello");

        byte[] shared = DeriveRawSecret(local, serverPub);
        byte[] salt = Concat(pairMode ? pairingSecret! : existingPairKey!, clientNonce, serverNonce);
        string ids = clientId + "|" + hostId;
        byte[] authKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, salt,
            Encoding.UTF8.GetBytes((pairMode ? "osmium-lan-pair-auth-v1|" : "osmium-lan-session-auth-v1|") + ids));
        string transcript = MakeTranscript(clientId, hostId, clientNonce, serverNonce, clientPub, serverPub);
        byte[] clientProof = HMACSHA256.HashData(authKey, Encoding.UTF8.GetBytes(transcript + "|client"));
        await LanSecureChannel.WritePlainJsonAsync(stream, new { v = 1, type = "client_proof", proof = Convert.ToBase64String(clientProof) }, ct)
            .ConfigureAwait(false);
        using JsonDocument proofDoc = await LanSecureChannel.ReadPlainJsonAsync(stream, ct).ConfigureAwait(false);
        byte[] serverProof = Convert.FromBase64String(GetString(proofDoc.RootElement, "proof"));
        byte[] expected = HMACSHA256.HashData(authKey, Encoding.UTF8.GetBytes(transcript + "|server"));
        if (!CryptographicOperations.FixedTimeEquals(serverProof, expected))
            throw new CryptographicException("LAN host proof rejected");

        byte[] pairKey = pairMode
            ? HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, salt, PairSaltInfo)
            : (byte[])existingPairKey!.Clone();
        byte[] sessionKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32,
            Concat(pairKey, clientNonce, serverNonce), SessionInfo);
        var channel = CreateChannel(stream, sessionKey, isClient: true);
        CryptographicOperations.ZeroMemory(shared);
        CryptographicOperations.ZeroMemory(authKey);
        CryptographicOperations.ZeroMemory(salt);
        return new LanHandshakeResult(channel, pairKey, sessionKey, hostId, GetString(server, "device_name"), pairMode);
    }

    private static LanSecureChannel CreateChannel(NetworkStream stream, byte[] sessionKey, bool isClient)
    {
        byte[] c2h = HKDF.DeriveKey(HashAlgorithmName.SHA256, sessionKey, 32, null, Encoding.ASCII.GetBytes("osmium-lan-c2h"));
        byte[] h2c = HKDF.DeriveKey(HashAlgorithmName.SHA256, sessionKey, 32, null, Encoding.ASCII.GetBytes("osmium-lan-h2c"));
        return isClient ? new LanSecureChannel(stream, c2h, h2c, true) : new LanSecureChannel(stream, h2c, c2h, false);
    }

    private static byte[] DeriveRawSecret(ECDiffieHellman local, byte[] rawPublic)
    {
        var parameters = new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = rawPublic.AsSpan(1, 32).ToArray(), Y = rawPublic.AsSpan(33, 32).ToArray() }
        };
        using ECDiffieHellman remote = ECDiffieHellman.Create(parameters);
        return local.DeriveRawSecretAgreement(remote.PublicKey);
    }

    private static byte[] ExportRawPublic(ECDiffieHellman key)
    {
        var p = key.ExportParameters(false);
        byte[] result = new byte[65];
        result[0] = 4;
        p.Q.X!.CopyTo(result, 1);
        p.Q.Y!.CopyTo(result, 33);
        return result;
    }

    private static string MakeTranscript(string clientId, string hostId, byte[] clientNonce, byte[] serverNonce,
        byte[] clientPub, byte[] serverPub) => string.Join('|', "osmium-lan-handshake-v1", clientId, hostId,
        Convert.ToBase64String(clientNonce), Convert.ToBase64String(serverNonce),
        Convert.ToBase64String(clientPub), Convert.ToBase64String(serverPub));

    private static byte[] Concat(params byte[][] arrays)
    {
        int len = arrays.Sum(a => a.Length);
        byte[] result = new byte[len];
        int offset = 0;
        foreach (byte[] a in arrays) { Buffer.BlockCopy(a, 0, result, offset, a.Length); offset += a.Length; }
        return result;
    }

    private static string GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
    private static int GetInt(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.TryGetInt32(out int n) ? n : 0;
    private static string NormalizeId(string value) => new(value.Where(char.IsAsciiLetterOrDigit).Take(64).ToArray());
}
