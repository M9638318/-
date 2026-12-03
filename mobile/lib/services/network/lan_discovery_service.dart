import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter/services.dart';

import 'lan_peer.dart';

/// LAN discovery only. Announcements are unauthenticated and must never be
/// used as proof of identity or as authorization to open a remote session.
class LanDiscoveryService {
  LanDiscoveryService({
    required String deviceId,
    required String deviceName,
    this.platform = 'android',
    this.role = 'both',
  }) : _deviceId = _normalizeDeviceId(deviceId),
       _deviceName = _normalizeDeviceName(deviceName);

  static const int discoveryPort = 47991;
  static const int protocolVersion = 1;
  static const String protocolName = 'osmium-lan';
  static const MethodChannel _native = MethodChannel('com.osmium.mobile/native');
  static const Duration _broadcastInterval = Duration(seconds: 2);
  static const Duration _peerTtl = Duration(seconds: 10);

  final String platform;
  final String role;
  final Map<String, LanPeer> _peers = <String, LanPeer>{};
  final StreamController<List<LanPeer>> _peersController =
      StreamController<List<LanPeer>>.broadcast(sync: true);

  String _deviceId;
  String _deviceName;
  RawDatagramSocket? _socket;
  StreamSubscription<RawSocketEvent>? _socketSubscription;
  Timer? _broadcastTimer;
  bool _disposed = false;
  List<InternetAddress> _broadcastTargets = <InternetAddress>[InternetAddress('255.255.255.255')];

  Stream<List<LanPeer>> get peersStream => _peersController.stream;
  List<LanPeer> get peers => List<LanPeer>.unmodifiable(_sortedPeers());
  bool get isRunning => _socket != null;

  void updateIdentity({required String deviceId, required String deviceName}) {
    _deviceId = _normalizeDeviceId(deviceId);
    _deviceName = _normalizeDeviceName(deviceName);
    unawaited(_broadcastOnce());
  }

  Future<void> start() async {
    if (_disposed) throw StateError('LanDiscoveryService is disposed');
    if (_socket != null) return;

    final socket = await RawDatagramSocket.bind(
      InternetAddress.anyIPv4,
      discoveryPort,
      reuseAddress: true,
    );
    socket.broadcastEnabled = true;
    _socket = socket;
    await _refreshBroadcastTargets();
    _socketSubscription = socket.listen(
      _onSocketEvent,
      onError: (Object error, StackTrace stackTrace) {},
    );
    await _broadcastOnce();
    _broadcastTimer = Timer.periodic(_broadcastInterval, (_) {
      unawaited(_refreshBroadcastTargets().then((_) => _broadcastOnce()));
      _removeExpiredPeers();
    });
  }

  Future<void> _broadcastOnce() async {
    final socket = _socket;
    if (socket == null || _disposed || _deviceId.length < 6 || _deviceName.isEmpty) {
      return;
    }

    final payload = <String, Object>{
      'protocol': protocolName,
      'version': protocolVersion,
      'type': 'announce',
      'deviceId': _deviceId,
      'deviceName': _deviceName,
      'platform': platform,
      'role': role,
      'sentAtUtc': DateTime.now().toUtc().millisecondsSinceEpoch,
    };
    final bytes = utf8.encode(jsonEncode(payload));
    if (bytes.length > 1200) return;

    for (final target in _broadcastTargets) {
      try {
        socket.send(bytes, target, discoveryPort);
      } on SocketException {
        // Interface changes and unavailable broadcast routes are transient.
        // Other interfaces are still attempted in the same broadcast cycle.
      }
    }
  }

  Future<void> _refreshBroadcastTargets() async {
    final targets = <String>{'255.255.255.255'};
    try {
      final nativeTargets = await _native.invokeListMethod<String>('getLanBroadcastAddresses');
      for (final value in nativeTargets ?? const <String>[]) {
        if (_isPrivateOrLinkLocalIpv4(value)) targets.add(value);
      }
    } on PlatformException {
      // The global broadcast remains a fallback on older or restricted devices.
    } on MissingPluginException {
      // The global broadcast remains a fallback if the native bridge is absent.
    }
    _broadcastTargets = targets.map((value) => InternetAddress(value)).toList(growable: false);
  }

  void _onSocketEvent(RawSocketEvent event) {
    if (event != RawSocketEvent.read) return;
    final socket = _socket;
    if (socket == null) return;

    Datagram? datagram;
    while ((datagram = socket.receive()) != null) {
      final packet = datagram!;
      if (!_isPrivateOrLinkLocalIpv4(packet.address.address)) continue;
      if (packet.data.isEmpty || packet.data.length > 1200) continue;

      try {
        final decoded = jsonDecode(utf8.decode(packet.data));
        if (decoded is! Map<String, dynamic>) continue;
        if (decoded['protocol'] != protocolName ||
            decoded['version'] != protocolVersion ||
            decoded['type'] != 'announce') {
          continue;
        }

        final id = _normalizeDeviceId(decoded['deviceId']?.toString() ?? '');
        final name = _normalizeDeviceName(decoded['deviceName']?.toString() ?? '');
        final peerPlatform = decoded['platform']?.toString() ?? '';
        final peerRole = decoded['role']?.toString() ?? 'both';
        if (id.length < 6 || name.isEmpty ||
            (peerPlatform != 'windows' && peerPlatform != 'android') ||
            (peerRole != 'host' && peerRole != 'client' && peerRole != 'both') ||
            id == _deviceId) {
          continue;
        }

        _peers[id] = LanPeer(
          deviceId: id,
          deviceName: name,
          platform: peerPlatform,
          role: peerRole,
          address: packet.address.address,
          lastSeen: DateTime.now().toUtc(),
          protocolVersion: protocolVersion,
        );
        _emitPeers();
      } on FormatException {
        // Ignore malformed or non-UTF8 UDP datagrams.
      } on TypeError {
        // Ignore unexpected JSON shapes.
      }
    }
  }

  void _removeExpiredPeers() {
    final cutoff = DateTime.now().toUtc().subtract(_peerTtl);
    final staleIds = _peers.entries
        .where((entry) => entry.value.lastSeen.isBefore(cutoff))
        .map((entry) => entry.key)
        .toList(growable: false);
    if (staleIds.isEmpty) return;
    for (final id in staleIds) {
      _peers.remove(id);
    }
    _emitPeers();
  }

  List<LanPeer> _sortedPeers() {
    final result = _peers.values.toList(growable: false);
    result.sort((a, b) => a.deviceName.toLowerCase().compareTo(b.deviceName.toLowerCase()));
    return result;
  }

  void _emitPeers() {
    if (!_peersController.isClosed) {
      _peersController.add(List<LanPeer>.unmodifiable(_sortedPeers()));
    }
  }

  static String _normalizeDeviceId(String value) {
    final normalized = value.trim().replaceAll(RegExp(r'[^A-Za-z0-9]'), '');
    return normalized.length >= 6 ? normalized.substring(0, 64) : '';
  }

  static String _normalizeDeviceName(String value) {
    final normalized = value.trim();
    if (normalized.isEmpty) return '';
    return normalized.length > 64 ? normalized.substring(0, 64) : normalized;
  }

  static bool _isPrivateOrLinkLocalIpv4(String value) {
    final parts = value.split('.');
    if (parts.length != 4) return false;
    final octets = parts.map((part) => int.tryParse(part)).toList(growable: false);
    if (octets.any((value) => value == null || value < 0 || value > 255)) {
      return false;
    }
    final a = octets[0]!;
    final b = octets[1]!;
    return a == 10 ||
        (a == 172 && b >= 16 && b <= 31) ||
        (a == 192 && b == 168) ||
        (a == 169 && b == 254);
  }

  Future<void> dispose() async {
    if (_disposed) return;
    _disposed = true;
    _broadcastTimer?.cancel();
    _broadcastTimer = null;
    await _socketSubscription?.cancel();
    _socketSubscription = null;
    _socket?.close();
    _socket = null;
    _peers.clear();
    await _peersController.close();
  }
}
