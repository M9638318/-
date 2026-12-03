using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using Osmium.Core.Interop;
using Osmium.Core.Models;
using Osmium.Core.Network;

namespace Osmium.Core.Services;

public sealed class RemotePowerActionOutcome
{
    public bool Ok
    {
        get;
        init;
    }

    public int Code
    {
        get;
        init;
    }

    public string Action
    {
        get;
        init;
    } = string.Empty;

    public bool AlreadyOnline
    {
        get;
        init;
    }

    public int DelaySeconds
    {
        get;
        init;
    }

    public int RelayedCount
    {
        get;
        init;
    }

    public int SameSubnetRelayedCount
    {
        get;
        init;
    }

    public int LocalPacketsSent
    {
        get;
        init;
    }

    public string ErrorMessage
    {
        get;
        init;
    } = string.Empty;
}

public sealed class EngineService : IDisposable
{
    private const int LanIpv4TransportRoute = 1; // native TransportRoute::LanIPv4
    private readonly OsmiumLogDelegate _nativeLogDelegate;
    private readonly Timer _ltokenRefreshTimer;
    private int _rotatingWsAuth;
    private long _lastWsAuthRotateTickMs;
    private bool _initialized;
    private int _disposed;
    private readonly SemaphoreSlim _lanHostSessionGate = new(1, 1);
    private readonly SemaphoreSlim _lanBrokerRetryGate = new(1, 1);

    public SettingsService SettingsService
    {
        get;
    }

    public LoggingService Logging
    {
        get;
    }

    public SignalingClient Signaling
    {
        get;
    }

    public LanDiscoveryService LanDiscovery
    {
        get;
    }

    public LanPairingBroker LanPairing
    {
        get;
    }

    public AccountService AccountService
    {
        get;
    }

    public P2PCoordinator Coordinator
    {
        get;
    }

    public DeviceWallpaperStore DeviceWallpapers
    {
        get;
    }

    public RemotePowerService RemotePower
    {
        get;
    }

    public QuickLaunchHostService QuickLaunch
    {
        get;
    }

    public OsmiumCapabilities Capabilities
    {
        get;
        private set;
    }

    public IReadOnlyList<OsmiumDisplayInfo> Displays
    {
        get;
        private set;
    } = [];

    public IReadOnlyList<OsmiumGpuInfo> Gpus
    {
        get;
        private set;
    } = [];

    public EngineService(string? overrideDataDirectory = null, bool isServiceHostMode = false)
    {
        SettingsService = new SettingsService(overrideDataDirectory, isServiceHostMode);
        Logging = new LoggingService(SettingsService.DataDirectory);
        LocalProxyPolicy.Bypass = SettingsService.Settings.BypassLocalProxy;
        Signaling = new SignalingClient(Logging);
        LanDiscovery = new LanDiscoveryService(
            SettingsService.Identity.DeviceId,
            SettingsService.Identity.DeviceName,
            platform: "windows",
            role: "host",
            info: Logging.Info,
            warn: Logging.Warn);
        LanPairing = new LanPairingBroker(
            SettingsService.Identity.DeviceId,
            SettingsService.Identity.DeviceName,
            SettingsService.DataDirectory,
            Logging.Info);
        LanPairing.SecurePeerConnected += HandleLanPairingPeerAsync;
        NetworkChange.NetworkAddressChanged += OnLanNetworkAddressChanged;
        AccountService = new AccountService(SettingsService, Logging);
        Coordinator = new P2PCoordinator(SettingsService, Signaling, AccountService, Logging);
        DeviceWallpapers = new DeviceWallpaperStore(SettingsService.DataDirectory, Logging);
        RemotePower = new RemotePowerService(SettingsService, AccountService, Coordinator, Logging);
        QuickLaunch = new QuickLaunchHostService(SettingsService, AccountService, Signaling, Coordinator, Logging);

        AccountService.DeviceRemoved += deviceId => DeviceWallpapers.RemoveWallpaper(deviceId);
        AccountService.CanAdoptDeviceId = deviceId => !Signaling.IsDeviceIdRejectedForAuth(deviceId);
        AccountService.LoginSessionApplied += () => Signaling.ClearRejectedAuthDeviceId();

        Signaling.AccountDevicesSyncReceived += devices =>
            AccountService.UpdateSameAccountDevicesFromPush(devices);

        Signaling.AccountRevokedReceived += _ =>
            AccountService.HandleRemoteRevoked();

        Signaling.DeviceIdReassigned += (newDeviceId, newDeviceSecret) =>
            SettingsService.AdoptAssignedDeviceId(newDeviceId, newDeviceSecret);

        SettingsService.DeviceIdChanged += newDeviceId =>
        {
            Signaling.UpdateDeviceIdentity(
                newDeviceId,
                SettingsService.Identity.DeviceSecret,
                AccountService.CurrentLtoken);
            LanDiscovery.UpdateIdentity(newDeviceId, SettingsService.Identity.DeviceName);
        };

        Signaling.PowerCommandReceived += RemotePower.HandlePowerCommand;
        Signaling.PowerWolRelayReceived += RemotePower.HandleWolRelay;
        Signaling.NetworkAddressUpdated += () => _ = SyncSignalingStatusAsync();

        AccountService.SessionChanged += () =>
        {
            _ = Signaling.UpdateAuthTokenAsync(AccountService.CurrentLtoken);
            _ = SyncSignalingStatusAsync();
        };

        Signaling.AccountAuthStatusChanged += authed =>
        {
            if (!authed && AccountService.IsLoggedIn)
            {
                if (Signaling.IsDeviceIdRejectedForAuth(AccountService.BoundDeviceId))
                {
                    Logging.Warn(
                        $"Skipping automatic signaling auth refresh: account session device ID {AccountService.BoundDeviceId} was rejected by signaling server");
                    return;
                }

                long nowTick = Environment.TickCount64;
                long lastTick = Volatile.Read(ref _lastWsAuthRotateTickMs);
                if (lastTick == 0 || nowTick - lastTick >= 15_000)
                {
                    _ = EnsureFreshLtokenForSignalingAsync();
                }
            }
            else if (authed && AccountService.IsLoggedIn)
            {
                _ = AccountService.RefreshDevicesAsync();
            }
        };

        _ltokenRefreshTimer = new Timer(_ =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (!AccountService.IsLoggedIn) return;
            if (Signaling.IsDeviceIdRejectedForAuth(AccountService.BoundDeviceId)) return;
            if (AccountService.IsLtokenExpiringSoon ||
                (Signaling.State == SignalingConnectionState.Connected && !Signaling.IsAccountAuthenticated))
            {
                _ = EnsureFreshLtokenForSignalingAsync();
            }
        }, null,
            OsmiumEditionMode.IsLanOnly ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(6),
            OsmiumEditionMode.IsLanOnly ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(6));

        _nativeLogDelegate = message => Logging.RawNative(message);
    }

    private void OnLanNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (!OsmiumEditionMode.IsLanOnly || Volatile.Read(ref _disposed) != 0) return;
        _ = EnsureLanPairingBrokerAsync();
    }

    private async Task EnsureLanPairingBrokerAsync()
    {
        try
        {
            // Give DHCP/Wi-Fi interface state time to settle before binding.
            await Task.Delay(TimeSpan.FromSeconds(1.2)).ConfigureAwait(false);
            await _lanBrokerRetryGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                if (LanPairing.IsRunning)
                {
                    if (LanPairing.RefreshListeners())
                        Logging.Info("LAN secure pairing listeners refreshed after network interface change.");
                }
                else
                {
                    await LanPairing.StartAsync().ConfigureAwait(false);
                    Logging.Info("LAN secure pairing broker started after network interface change.");
                }
            }
            finally { _lanBrokerRetryGate.Release(); }
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _disposed) == 0)
                Logging.Warn($"LAN pairing broker retry failed: {ex.Message}");
        }
    }

    public bool Initialize()
    {
        if (_initialized) return true;

        try
        {
            string dbPath = Path.Combine(AppContext.BaseDirectory, "gamecontrollerdb.txt");
            if (!File.Exists(dbPath)) dbPath = string.Empty;

            if (NativeMethods.Osmium_Init(dbPath, _nativeLogDelegate) == 0)
            {
                Logging.Error("Failed to initialize OsmiumEngine.dll");
                return false;
            }

            _initialized = true;
            RefreshDisplays();
            RefreshGpus();
            _ = Task.Run(ProbeCapabilitiesSafe);

            // LAN discovery is independent from cloud signaling. At this stage it
            // only advertises presence; it does not establish or authorize sessions.
            LanDiscovery.UpdateIdentity(SettingsService.Identity.DeviceId, SettingsService.Identity.DeviceName);
            LanDiscovery.Start();
            if (OsmiumEditionMode.IsLanOnly)
            {
                try
                {
                    LanPairing.StartAsync().GetAwaiter().GetResult();
                    Logging.Info("LAN secure pairing broker started.");
                }
                catch (Exception ex)
                {
                    Logging.Warn($"LAN pairing broker did not start (no usable LAN interface or port unavailable): {ex.Message}");
                }
            }

            ConnectSignaling();

            return true;
        }
        catch (Exception ex)
        {
            Logging.Error($"Native engine initialization failed: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private async Task HandleLanPairingPeerAsync(LanSecureConnection connection)
    {
        try
        {
            await using (connection)
            {
                if (connection.Handshake.IsNewPairing)
                {
                    await connection.Channel.SendJsonAsync(new
                    {
                        type = "pairing_complete",
                        deviceId = SettingsService.Identity.DeviceId,
                        deviceName = SettingsService.Identity.DeviceName,
                        paired = true,
                        protocol = 1
                    }).ConfigureAwait(false);
                    using var pairingTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    using var response = await connection.Channel.ReceiveJsonAsync(pairingTimeout.Token).ConfigureAwait(false);
                    if (GetJsonString(response.RootElement, "type") == "pairing_ack")
                        Logging.Info($"LAN pairing acknowledged by {connection.PeerDeviceName}.");
                    return;
                }

                using var sessionTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var request = await connection.Channel.ReceiveJsonAsync(sessionTimeout.Token).ConfigureAwait(false);
                if (GetJsonString(request.RootElement, "type") != "session_start")
                    throw new InvalidDataException("配对设备未发送有效的 LAN 会话请求");
                await RunLanHostSessionAsync(connection, request.RootElement).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            Logging.Info($"LAN peer timed out: {connection.PeerDeviceName}");
        }
        catch (Exception ex)
        {
            Logging.Warn($"LAN secure session ended: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task RunLanHostSessionAsync(LanSecureConnection connection, JsonElement request)
    {
        if (!await _lanHostSessionGate.WaitAsync(0).ConfigureAwait(false))
        {
            await connection.Channel.SendJsonAsync(new { type = "session_error", code = "HOST_BUSY", message = "电脑正在被其他设备控制" }).ConfigureAwait(false);
            return;
        }

        IntPtr videoTransport = IntPtr.Zero;
        IntPtr audioTransport = IntPtr.Zero;
        IntPtr hostHandle = IntPtr.Zero;
        bool hostAudioReady = false;
        OsmiumHostEndedDelegate? endedCallback = null;
        OsmiumHostDriverConfirmDelegate? driverConfirmCallback = null;
        Task<(int ok, int route, string endpoint)>? audioConnectTask = null;
        var ended = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var settings = SettingsService.Settings;
            if (!settings.AllowRemoteControl)
                throw new UnauthorizedAccessException("Windows 设置中已关闭允许远程控制");

            string clientCandidates = ValidateLanCandidates(GetJsonString(request, "videoCandidates"));
            string clientAudioCandidates = ValidateLanCandidates(GetJsonString(request, "audioCandidates"), allowEmpty: true);
            // The host generates the media token only after the paired control
            // channel is authenticated. The Android client never chooses it.
            byte[] sessionToken = RandomNumberGenerator.GetBytes(16);
            bool viewOnly = GetJsonBool(request, "viewOnly");

            byte[] sessionKey = connection.Handshake.SessionKey;
            byte[] audioKey;
            using (var hmac = new HMACSHA256(sessionKey))
                audioKey = hmac.ComputeHash(Encoding.ASCII.GetBytes("OSM2-AUDIO-KEY"));
            byte[] audioToken = (byte[])sessionToken.Clone();
            audioToken[15] ^= 0xA5;
            byte[] authTag = HMACSHA256.HashData(sessionKey,
                Encoding.ASCII.GetBytes("OSMIUM-LAN-UDP-AUTH-V1|" + Convert.ToHexString(sessionToken)));

            var candidates = new StringBuilder(16384);
            if (NativeMethods.Osmium_CreateLanTransport(out videoTransport, candidates, candidates.Capacity) == 0 || videoTransport == IntPtr.Zero)
                throw new InvalidOperationException("无法创建本地视频 UDP 传输端口");
            string hostCandidates = candidates.ToString();

            string hostAudioCandidates = "[]";
            if (settings.HostCaptureAudio && NativeMethods.Osmium_CreateLanTransport(out audioTransport, candidates, candidates.Capacity) != 0 && audioTransport != IntPtr.Zero)
            {
                hostAudioCandidates = candidates.ToString();
            }

            await connection.Channel.SendJsonAsync(new
            {
                type = "session_offer",
                v = 1,
                sessionToken = Convert.ToBase64String(sessionToken),
                authTag = Convert.ToBase64String(authTag),
                videoCandidates = hostCandidates,
                audioCandidates = hostAudioCandidates
            }).ConfigureAwait(false);

            var videoConnectTask = Task.Run(() =>
            {
                int route = 0;
                var endpoint = new StringBuilder(256);
                int ok = NativeMethods.Osmium_ConnectPeerP2P(videoTransport, sessionToken, 2, clientCandidates, 4500, out route, endpoint, endpoint.Capacity);
                return (ok, route, endpoint: endpoint.ToString());
            });
            if (audioTransport != IntPtr.Zero && clientAudioCandidates != "[]")
            {
                audioConnectTask = Task.Run(() =>
                {
                    int route = 0;
                    var endpoint = new StringBuilder(256);
                    int ok = NativeMethods.Osmium_ConnectPeerP2P(audioTransport, audioToken, 2, clientAudioCandidates, 1800, out route, endpoint, endpoint.Capacity);
                    return (ok, route, endpoint: endpoint.ToString());
                });
            }

            var videoConnect = await videoConnectTask.ConfigureAwait(false);
            if (videoConnect.ok == 0 || videoConnect.route != LanIpv4TransportRoute)
                throw new IOException("LAN 视频 UDP 直连失败或协商到了非 LAN 路由；请检查同一子网、客户端隔离和 Windows 防火墙");
            // Punch messages are protocol control packets and must remain in their
            // native bootstrap format. Turn on AES-GCM only after the direct peer
            // has been selected, before the authenticated media handshake starts.
            ConfigureLanNativeTransport(videoTransport, sessionKey);
            await connection.Channel.SendJsonAsync(new { type = "host_transport_ready", route = videoConnect.route }).ConfigureAwait(false);
            using (var readyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            using (var ready = await connection.Channel.ReceiveJsonAsync(readyTimeout.Token).ConfigureAwait(false))
            {
                if (GetJsonString(ready.RootElement, "type") != "client_transport_ready")
                    throw new InvalidDataException("Android 尚未完成 LAN UDP 传输连接");
            }

            if (NativeMethods.Osmium_WaitClientAuthHost(videoTransport, authTag, new byte[32], 0, 10000, out var negotiated) != 1)
                throw new UnauthorizedAccessException("LAN 媒体通道鉴权失败");

            if (audioConnectTask != null)
            {
                try
                {
                    var audioResult = await audioConnectTask.ConfigureAwait(false);
                    hostAudioReady = audioResult.ok != 0 && audioResult.route == LanIpv4TransportRoute;
                    if (hostAudioReady && audioTransport != IntPtr.Zero)
                        ConfigureLanNativeTransport(audioTransport, audioKey);
                }
                catch (Exception ex) { Logging.Warn($"LAN audio setup skipped: {ex.Message}"); }
            }

            var hostCfg = new OsmiumHostConfig
            {
                DisplayIndex = settings.HostDisplayIndex,
                MaxWidth = settings.HostMaxWidth,
                MaxHeight = settings.HostMaxHeight,
                MaxFps = settings.HostLimitVideoRates ? settings.HostMaxFps : 0,
                MaxBitrateKbps = settings.HostLimitVideoRates ? settings.HostMaxBitrateKbps : 0,
                CodecPreference = (int)settings.HostCodec,
                EncoderPreference = (int)settings.HostEncoderMode,
                CaptureAudio = settings.HostCaptureAudio && hostAudioReady ? 1 : 0,
                AllowInputControl = !viewOnly && settings.HostAllowInputControl ? 1 : 0,
                CaptureCursor = settings.HostCaptureCursor ? 1 : 0,
                AllowRemoteDriverMgmt = 0,
                RequireLocalDriverConfirm = settings.HostRequireDriverConfirm ? 1 : 0,
                PreferredEncoderGpuId = string.IsNullOrWhiteSpace(settings.PreferredEncoderGpuId) ? null : settings.PreferredEncoderGpuId.Trim()
            };

            endedCallback = (_, message) => ended.TrySetResult(message ?? "Host ended session");
            driverConfirmCallback = _ => 0;
            var callbacks = new OsmiumHostCallbacks
            {
                OnStatsUpdated = IntPtr.Zero,
                OnEnded = Marshal.GetFunctionPointerForDelegate(endedCallback),
                OnLog = IntPtr.Zero,
                OnConfirmDriverAction = Marshal.GetFunctionPointerForDelegate(driverConfirmCallback),
                OnAuxData = IntPtr.Zero
            };
            if (NativeMethods.Osmium_StartHostSession(videoTransport, in hostCfg, in negotiated, in callbacks, out hostHandle) == 0 || hostHandle == IntPtr.Zero)
                throw new InvalidOperationException("Windows 原生屏幕采集或编码器启动失败");

            if (hostAudioReady && audioTransport != IntPtr.Zero)
                NativeMethods.Osmium_AttachHostAudioTransport(hostHandle, audioTransport);
            else if (settings.HostCaptureAudio)
                Logging.Warn("LAN audio UDP was unavailable; video remains active without audio");

            await connection.Channel.SendJsonAsync(new { type = "session_ready", audio = hostAudioReady }).ConfigureAwait(false);
            Logging.Info($"LAN session started: {connection.PeerDeviceName}; route={videoConnect.route}; endpoint={videoConnect.endpoint}; viewOnly={viewOnly}");

            while (true)
            {
                Task<JsonDocument> receive = connection.Channel.ReceiveJsonAsync();
                Task delay = Task.Delay(TimeSpan.FromSeconds(20));
                Task winner = await Task.WhenAny(receive, ended.Task, delay).ConfigureAwait(false);
                if (winner == ended.Task)
                {
                    string reason = await ended.Task.ConfigureAwait(false);
                    try { await connection.Channel.SendJsonAsync(new { type = "session_ended", reason }).ConfigureAwait(false); } catch { }
                    break;
                }
                if (winner == delay)
                    throw new TimeoutException("LAN 心跳超时，连接已断开");
                using JsonDocument control = await receive.ConfigureAwait(false);
                string controlType = GetJsonString(control.RootElement, "type");
                if (controlType == "session_stop") break;
                if (controlType == "session_ping")
                    await connection.Channel.SendJsonAsync(new { type = "session_pong", tick = Environment.TickCount64 }).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            try { await connection.Channel.SendJsonAsync(new { type = "session_error", code = "LAN_SESSION_FAILED", message = ex.Message }).ConfigureAwait(false); } catch { }
            Logging.Warn($"LAN host session failed: {ex.Message}");
        }
        finally
        {
            if (audioConnectTask != null && !audioConnectTask.IsCompleted)
            {
                try { await audioConnectTask.ConfigureAwait(false); } catch { }
            }
            if (hostHandle != IntPtr.Zero)
            {
                try { NativeMethods.Osmium_StopHostSession(hostHandle); } catch { }
            }
            if (audioTransport != IntPtr.Zero)
            {
                try { NativeMethods.Osmium_DestroyTransport(audioTransport); } catch { }
            }
            if (videoTransport != IntPtr.Zero)
            {
                try { NativeMethods.Osmium_DestroyTransport(videoTransport); } catch { }
            }
            if (endedCallback != null) GC.KeepAlive(endedCallback);
            if (driverConfirmCallback != null) GC.KeepAlive(driverConfirmCallback);
            _lanHostSessionGate.Release();
        }
    }

    private static void ConfigureLanNativeTransport(IntPtr transport, byte[] key)
    {
        if (NativeMethods.Osmium_SetTransportKey(transport, key) == 0 ||
            NativeMethods.Osmium_SetTransportEncryption(transport, 1) == 0 ||
            NativeMethods.Osmium_SetTransportKcpEnabled(transport, 0) == 0)
            throw new CryptographicException("原生 LAN UDP 加密初始化失败");
    }

    private static string ValidateLanCandidates(string json, bool allowEmpty = false)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 16384)
            throw new InvalidDataException("LAN candidate list missing or too large");
        using JsonDocument document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("LAN candidate list invalid");
        var accepted = new List<object>();
        foreach (var item in document.RootElement.EnumerateArray().Take(32))
        {
            string ipText = GetJsonString(item, "ip");
            string type = GetJsonString(item, "type");
            int port = GetJsonInt(item, "port");
            if (type != "lan4" || port is < 1 or > 65535 || !System.Net.IPAddress.TryParse(ipText, out var ip) ||
                ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                !LanDiscoveryService.IsPrivateOrLinkLocalAddress(ip)) continue;
            accepted.Add(new { ip = ip.ToString(), port, type = "lan4" });
        }
        if (!allowEmpty && accepted.Count == 0) throw new InvalidDataException("No private IPv4 LAN candidates were supplied");
        return JsonSerializer.Serialize(accepted);
    }

    private static string GetJsonString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;
    private static int GetJsonInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.TryGetInt32(out int result) ? result : 0;
    private static bool GetJsonBool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public string CreateLanPairingInvite() => LanPairing.CreatePairingInvite();

    public void RefreshDisplays()
    {
        if (!_initialized) return;

        try
        {
            var displays = new OsmiumDisplayInfo[16];
            int count = NativeMethods.Osmium_EnumDisplays(displays, displays.Length);
            Displays = displays.Take(count).ToArray();
        }
        catch (Exception ex)
        {
            Logging.Warn($"Failed to enumerate displays: {ex.Message}");
        }
    }

    public void RefreshGpus()
    {
        if (!_initialized) return;

        try
        {
            var gpus = new OsmiumGpuInfo[16];
            int count = NativeMethods.Osmium_EnumGpus(gpus, gpus.Length);
            Gpus = count > 0 ? gpus.Take(count).ToArray() : [];
        }
        catch (Exception ex)
        {
            Logging.Warn($"Failed to enumerate GPUs: {ex.Message}");
        }
    }

    private void ProbeCapabilitiesSafe()
    {
        if (!_initialized) return;

        try
        {
            if (NativeMethods.Osmium_ProbeCapabilities(out var caps) != 0)
            {
                Capabilities = caps;
                Logging.Info(
                    $"Capabilities: HWDecode={caps.HasHardwareDecoder != 0} ({caps.PreferredDecoderName}), HWEncode={caps.HasHardwareEncoder != 0} ({caps.PreferredEncoderName})");
            }
        }
        catch (Exception ex)
        {
            Logging.Warn($"Hardware capability probe failed: {ex.Message}");
        }
    }

    public void RefreshHardwareInfo()
    {
        if (!_initialized) return;

        RefreshDisplays();
        RefreshGpus();
        ProbeCapabilitiesSafe();
    }

    public LocalPowerProfile GetLocalPowerProfile()
    {
        bool allowRemotePower = SettingsService.Settings.HostAllowRemotePower &&
                                (!AccountService.IsLoggedIn || AccountService.IsProfileComplete);
        return WakeOnLanService.CollectLocalPowerProfile(allowRemotePower);
    }

    public void ConnectSignaling()
    {
        if (OsmiumEditionMode.IsLanOnly)
        {
            LanDiscovery.UpdateIdentity(SettingsService.Identity.DeviceId, SettingsService.Identity.DeviceName);
            Logging.Info("LAN Edition: SignalingClient.Start skipped.");
            return;
        }

        var id = SettingsService.Identity;
        var powerProfile = GetLocalPowerProfile();
        Signaling.Start(SettingsService.Settings.SignalingServerUrl, id.DeviceId, id.DeviceName,
            Coordinator.EffectiveAllowRemoteControl,
            AccountService.CurrentLtoken,
            powerProfile,
            SettingsService.Settings.HostAllowQuickLaunch,
            id.DeviceSecret);
    }

    public Task SyncSignalingStatusAsync()
    {
        LanDiscovery.UpdateIdentity(SettingsService.Identity.DeviceId, SettingsService.Identity.DeviceName);
        if (OsmiumEditionMode.IsLanOnly) return Task.CompletedTask;
        var powerProfile = GetLocalPowerProfile();
        return Signaling.UpdateStatusAsync(
            Coordinator.EffectiveAllowRemoteControl,
            SettingsService.Identity.DeviceName,
            powerProfile,
            SettingsService.Settings.HostAllowQuickLaunch);
    }

    public async Task<RemotePowerActionOutcome> RequestRemotePowerAsync(
        AccountDeviceDto target,
        string action,
        CancellationToken ct = default)
    {
        string normAction = (action ?? string.Empty).Trim().ToLowerInvariant();
        if (!AccountService.IsLoggedIn)
        {
            return new RemotePowerActionOutcome
            {
                Ok = false,
                Code = OsmiumErrorCode.AccountAuthRequired,
                Action = normAction,
                ErrorMessage = AccountService.FormatFriendlyError(OsmiumErrorCode.AccountAuthRequired, 401)
            };
        }

        if (!AccountService.IsProfileComplete)
        {
            return new RemotePowerActionOutcome
            {
                Ok = false,
                Code = OsmiumErrorCode.AccountProfileIncomplete,
                Action = normAction,
                ErrorMessage = AccountService.FormatFriendlyError(OsmiumErrorCode.AccountProfileIncomplete, 403)
            };
        }

        var apiRes = await AccountService.SendDevicePowerCommandAsync(target.DeviceId, normAction);
        if (!apiRes.Ok || apiRes.Data == null)
        {
            return new RemotePowerActionOutcome
            {
                Ok = false,
                Code = apiRes.Code,
                Action = normAction,
                ErrorMessage = AccountService.FormatFriendlyError(apiRes.Code, apiRes.HttpStatusCode)
            };
        }

        int localPacketsSent = 0;
        if (normAction == "wake" && !apiRes.Data.AlreadyOnline)
        {
            var macs = apiRes.Data.WolMacs.Count > 0 ? apiRes.Data.WolMacs : target.WolMacs;
            var broadcasts = apiRes.Data.WolBroadcasts.Count > 0 ? apiRes.Data.WolBroadcasts : target.WolBroadcasts;
            if (macs.Count > 0)
            {
                try
                {
                    var report = await WakeOnLanService.SendMagicPacketsAsync(
                        macs,
                        broadcasts,
                        [9, 7],
                        repeatCount: 3,
                        ct: ct);
                    localPacketsSent = report.PacketsSent;
                }
                catch (Exception ex)
                {
                    Logging.Warn($"Local Wake-on-LAN broadcast failed for {target.DeviceId}: {ex.Message}");
                }
            }
        }

        return new RemotePowerActionOutcome
        {
            Ok = true,
            Code = OsmiumErrorCode.Ok,
            Action = normAction,
            AlreadyOnline = apiRes.Data.AlreadyOnline,
            DelaySeconds = apiRes.Data.DelaySeconds,
            RelayedCount = apiRes.Data.RelayedCount,
            SameSubnetRelayedCount = apiRes.Data.SameSubnetRelayedCount,
            LocalPacketsSent = localPacketsSent
        };
    }

    public IReadOnlyList<OsmiumGamepadInfo> GetConnectedGamepads()
    {
        if (!_initialized) return [];
        var list = new OsmiumGamepadInfo[16];
        int count = NativeMethods.Osmium_GetConnectedGamepads(list, list.Length);
        return list.Take(count).ToArray();
    }

    public bool PollGamepadState(int joystickIndex, out OsmiumGamepadLiveState state)
    {
        if (!_initialized)
        {
            state = default;
            return false;
        }

        return NativeMethods.Osmium_PollGamepadState(joystickIndex, out state) != 0;
    }

    public bool AddGamepadMapping(string mapping)
    {
        if (!_initialized || string.IsNullOrWhiteSpace(mapping)) return false;
        return NativeMethods.Osmium_AddGamepadMapping(mapping) != 0;
    }

    /// <summary>
    /// Creates a local-only UDP transport and returns candidates from local interfaces.
    /// This entry point deliberately skips STUN/DNS; it does not perform pairing or session negotiation.
    /// </summary>
    public bool TryCreateLanTransport(out IntPtr transport, out string candidatesJson)
    {
        transport = IntPtr.Zero;
        candidatesJson = "[]";
        if (!_initialized) return false;

        var buffer = new System.Text.StringBuilder(16 * 1024);
        if (NativeMethods.Osmium_CreateLanTransport(out transport, buffer, buffer.Capacity) == 0)
        {
            transport = IntPtr.Zero;
            return false;
        }

        candidatesJson = buffer.ToString();
        return true;
    }

    public void DestroyLanTransport(IntPtr transport)
    {
        if (transport != IntPtr.Zero)
        {
            NativeMethods.Osmium_DestroyTransport(transport);
        }
    }

    private async Task EnsureFreshLtokenForSignalingAsync()
    {
        if (!AccountService.IsLoggedIn) return;
        if (Signaling.IsDeviceIdRejectedForAuth(AccountService.BoundDeviceId)) return;
        if (Interlocked.CompareExchange(ref _rotatingWsAuth, 1, 0) != 0) return;

        Volatile.Write(ref _lastWsAuthRotateTickMs, Environment.TickCount64);
        try
        {
            var res = await AccountService.RotateLtokenAsync();
            if (res.Ok && AccountService.HasLtoken)
            {
                await Signaling.UpdateAuthTokenAsync(AccountService.CurrentLtoken);
                _ = AccountService.RefreshDevicesAsync();
            }
        }
        catch (Exception ex)
        {
            Logging.Warn($"Signaling auth token refresh failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _rotatingWsAuth, 0);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _ltokenRefreshTimer.Dispose();
        NetworkChange.NetworkAddressChanged -= OnLanNetworkAddressChanged;
        try { LanPairing.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
        LanDiscovery.Dispose();
        QuickLaunch.Dispose();
        Coordinator.Dispose();
        Signaling.Dispose();
        AccountService.Dispose();
        if (_initialized)
        {
            NativeMethods.Osmium_Shutdown();
            _initialized = false;
        }

        Logging.Dispose();
    }
}