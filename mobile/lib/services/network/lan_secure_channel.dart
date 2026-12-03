// ignore_for_file: prefer_initializing_formals
import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:math';
import 'dart:typed_data';

import 'package:cryptography/cryptography.dart';

import 'lan_pairing_diagnostics.dart';

import '../storage/secure_storage_service.dart';

class LanPairingInvite {
  const LanPairingInvite({
    required this.hostDeviceId,
    required this.hostName,
    required this.address,
    required this.addresses,
    required this.port,
    required this.secret,
    required this.expiresAtUnixMs,
  });

  final String hostDeviceId;
  final String hostName;
  final String address;
  final List<String> addresses;
  final int port;
  final Uint8List secret;
  final int expiresAtUnixMs;

  static LanPairingInvite decode(String value) {
    const prefix = 'OSMIUM-LAN1:';
    if (!value.startsWith(prefix)) {
      throw const FormatException('不是有效的 Osmium LAN 配对邀请');
    }
    final raw = base64Url.decode(base64Url.normalize(value.substring(prefix.length)));
    final map = jsonDecode(utf8.decode(raw));
    if (map is! Map<String, dynamic> || map['version'] != 1) {
      throw const FormatException('配对邀请版本无效');
    }
    final address = map['address']?.toString() ?? '';
    final port = map['port'] is int ? map['port'] as int : 0;
    final expires = map['expiresAtUnixMs'] is int ? map['expiresAtUnixMs'] as int : 0;
    final hostId = map['hostDeviceId']?.toString() ?? '';
    final hostName = map['hostName']?.toString() ?? 'Osmium PC';
    final secretText = map['secretBase64Url']?.toString() ?? '';
    final secret = Uint8List.fromList(base64Url.decode(base64Url.normalize(secretText)));
    final rawAddresses = map['addresses'];
    final candidates = <String>{};
    if (rawAddresses is List) {
      for (final value in rawAddresses) {
        final candidate = value?.toString() ?? '';
        if (_isPrivateIpv4(candidate)) candidates.add(candidate);
      }
    }
    if (_isPrivateIpv4(address)) candidates.add(address);
    if (candidates.isEmpty || port < 1024 || port > 65535 ||
        expires < DateTime.now().millisecondsSinceEpoch ||
        expires > DateTime.now().add(const Duration(minutes: 10)).millisecondsSinceEpoch ||
        hostId.length < 6 || secret.length != 32) {
      throw const FormatException('配对邀请已过期或包含无效信息');
    }
    return LanPairingInvite(
      hostDeviceId: hostId,
      hostName: hostName,
      address: candidates.first,
      addresses: candidates.toList(growable: false),
      port: port,
      secret: secret,
      expiresAtUnixMs: expires,
    );
  }

  static bool _isPrivateIpv4(String value) {
    final parts = value.split('.');
    if (parts.length != 4) return false;
    final octets = parts.map(int.tryParse).toList(growable: false);
    if (octets.any((part) => part == null || part < 0 || part > 255)) return false;
    final a = octets[0]!;
    final b = octets[1]!;
    return a == 10 ||
        (a == 172 && b >= 16 && b <= 31) ||
        (a == 192 && b == 168) ||
        (a == 169 && b == 254);
  }
}

class LanSecureChannel {
  LanSecureChannel._({
    required Socket socket,
    required _SocketReader reader,
    required Uint8List sendKey,
    required Uint8List receiveKey,
    required bool isClient,
  }) : _socket = socket,
       _reader = reader,
       _sendAes = AesGcm.with256bits(),
       _receiveAes = AesGcm.with256bits(),
       _sendKey = SecretKey(sendKey),
       _receiveKey = SecretKey(receiveKey),
       _sendPrefix = ascii.encode(isClient ? 'C2H1' : 'H2C1'),
       _receivePrefix = ascii.encode(isClient ? 'H2C1' : 'C2H1');

  final Socket _socket;
  final _SocketReader _reader;
  final AesGcm _sendAes;
  final AesGcm _receiveAes;
  final SecretKey _sendKey;
  final SecretKey _receiveKey;
  final List<int> _sendPrefix;
  final List<int> _receivePrefix;
  int _sendSequence = 1;
  int _receiveSequence = 1;
  bool _closed = false;
  Future<void>? _sendTail;

  Future<void> sendJson(Map<String, Object?> value) async {
    if (_closed) throw StateError('LAN secure channel is closed');
    final previous = _sendTail ?? Future<void>.value();
    final next = Completer<void>();
    _sendTail = next.future;
    try {
      await previous;
      final plain = Uint8List.fromList(utf8.encode(jsonEncode(value)));
      if (plain.length > 1024 * 1024 - 24) throw const FormatException('LAN 消息过大');
      if (_sendSequence >= 0x7fffffffffffffff) throw StateError('LAN send sequence exhausted');
      final sequence = _sendSequence++;
      final seqBytes = _u64(sequence);
      final nonce = Uint8List.fromList([..._sendPrefix, ...seqBytes]);
      final aad = Uint8List.fromList([..._sendPrefix, ...seqBytes]);
      final box = await _sendAes.encrypt(plain, secretKey: _sendKey, nonce: nonce, aad: aad);
      final frame = Uint8List.fromList([...seqBytes, ...box.cipherText, ...box.mac.bytes]);
      final header = _u32(frame.length);
      _socket.add(header);
      _socket.add(frame);
      await _socket.flush();
    } finally {
      if (!next.isCompleted) next.complete();
    }
  }

  Future<Map<String, dynamic>> receiveJson() async {
    if (_closed) throw StateError('LAN secure channel is closed');
    final header = await _reader.readExactly(4);
    final frameLength = _readU32(header);
    if (frameLength < 24 || frameLength > 1024 * 1024) {
      throw const FormatException('LAN 密文帧长度无效');
    }
    final frame = await _reader.readExactly(frameLength);
    final sequence = _readU64(frame.sublist(0, 8));
    if (sequence != _receiveSequence || sequence == 0 || sequence >= 0x7fffffffffffffff) {
      throw const FormatException('检测到重放或乱序数据帧');
    }
    final seqBytes = frame.sublist(0, 8);
    final nonce = Uint8List.fromList([..._receivePrefix, ...seqBytes]);
    final aad = Uint8List.fromList([..._receivePrefix, ...seqBytes]);
    final cipherLength = frameLength - 24;
    final box = SecretBox(
      frame.sublist(8, 8 + cipherLength),
      nonce: nonce,
      mac: Mac(frame.sublist(8 + cipherLength)),
    );
    final plain = await _receiveAes.decrypt(box, secretKey: _receiveKey, aad: aad);
    _receiveSequence++;
    final decoded = jsonDecode(utf8.decode(plain));
    if (decoded is! Map<String, dynamic>) throw const FormatException('LAN 消息格式无效');
    return decoded;
  }

  Future<void> close() async {
    if (_closed) return;
    _closed = true;
    await _socket.flush().catchError((_) {});
    await _socket.close();
    await _reader.close();
  }

  static Uint8List _u32(int value) => Uint8List(4)..buffer.asByteData().setUint32(0, value, Endian.big);
  static int _readU32(List<int> bytes) => ByteData.sublistView(Uint8List.fromList(bytes)).getUint32(0, Endian.big);
  static Uint8List _u64(int value) => Uint8List(8)..buffer.asByteData().setUint64(0, value, Endian.big);
  static int _readU64(List<int> bytes) => ByteData.sublistView(Uint8List.fromList(bytes)).getUint64(0, Endian.big);
}

class LanSecureConnection {
  const LanSecureConnection({
    required this.channel,
    required this.peerDeviceId,
    required this.peerDeviceName,
    required this.pairKey,
    required this.sessionKey,
    required this.isNewPairing,
  });

  final LanSecureChannel channel;
  final String peerDeviceId;
  final String peerDeviceName;
  final Uint8List pairKey;
  final Uint8List sessionKey;
  final bool isNewPairing;

  Future<void> close() async {
    await channel.close();
    pairKey.fillRange(0, pairKey.length, 0);
    sessionKey.fillRange(0, sessionKey.length, 0);
  }
}

class LanPairingClient {
  LanPairingClient({required this.storage});

  final SecureStorageService storage;
  static const int defaultPort = 47992;
  final Ecdh _ecdh = Ecdh.p256(length: 32);
  final Hkdf _hkdf = Hkdf(hmac: Hmac.sha256(), outputLength: 32);
  final Hmac _hmac = Hmac.sha256();
  static const List<int> _pairSaltInfo = [111, 115, 109, 105, 117, 109, 45, 108, 97, 110, 45, 112, 97, 105, 114, 45, 107, 101, 121, 45, 118, 49];
  static const List<int> _sessionInfo = [111, 115, 109, 105, 117, 109, 45, 108, 97, 110, 45, 115, 101, 115, 115, 105, 111, 110, 45, 107, 101, 121, 45, 118, 49];

  Future<LanSecureConnection> pairWithInvite({
    required String invitation,
    required String clientDeviceId,
    required String clientDeviceName,
  }) async {
    final invite = LanPairingInvite.decode(invitation);
    final existing = await storage.loadLanPairingKey(invite.hostDeviceId);
    Object? lastError;
    try {
      // A Windows PC may have Wi-Fi, Ethernet, Hyper-V and VPN adapters at the
      // same time. The invitation carries every address on which the broker is
      // actually listening; try them in order instead of trusting one NIC.
      for (final address in invite.addresses) {
        LanPairingDiagnostics.record('尝试连接 Windows：$address:${invite.port}');
        try {
          return await _connect(
            address: address,
            port: invite.port,
            hostId: invite.hostDeviceId,
            hostName: invite.hostName,
            clientId: clientDeviceId,
            clientName: clientDeviceName,
            existingPairKey: existing,
            pairingSecret: existing == null ? invite.secret : null,
          );
        } catch (error, stackTrace) {
          lastError = error;
          LanPairingDiagnostics.record(
            '地址 $address 连接/握手失败：${error.runtimeType}: $error',
          );
          // Stack trace identifies the exact operation that failed. It contains
          // no invitation payload or cryptographic key material.
          final traceLines = stackTrace.toString().split('\n').take(8);
          for (final line in traceLines) {
            LanPairingDiagnostics.record('异常堆栈：$line');
          }
        }
      }
      final detail = lastError?.toString() ?? '未知连接错误';
      LanPairingDiagnostics.record('所有候选地址均失败；候选数量：${invite.addresses.length}');
      throw SocketException(
        '无法连接 Windows 局域网配对服务。已尝试地址：${invite.addresses.join(', ')}。'
        '请确认 Windows Osmium 正在运行、网络设为“专用”、TCP 47992 入站规则已启用，'
        '并且手机与电脑连接到同一 Wi-Fi/子网且路由器未启用 AP/客户端隔离。原始错误：$detail',
      );
    } finally {
      invite.secret.fillRange(0, invite.secret.length, 0);
      if (existing != null) existing.fillRange(0, existing.length, 0);
    }
  }

  Future<LanSecureConnection> connectPaired({
    required String address,
    required String hostId,
    required String hostName,
    required String clientDeviceId,
    required String clientDeviceName,
  }) async {
    if (!LanPairingInvite._isPrivateIpv4(address)) {
      throw const FormatException('拒绝连接非私有 IPv4 地址；Osmium LAN 仅支持本地网络');
    }
    final key = await storage.loadLanPairingKey(hostId);
    if (key == null || key.length != 32) throw StateError('此电脑尚未配对，请先扫描电脑端配对二维码');
    try {
      return await _connect(
        address: address,
        port: defaultPort,
        hostId: hostId,
        hostName: hostName,
        clientId: clientDeviceId,
        clientName: clientDeviceName,
        existingPairKey: key,
        pairingSecret: null,
      );
    } finally {
      key.fillRange(0, key.length, 0);
    }
  }

  Future<LanSecureConnection> _connect({
    required String address,
    required int port,
    required String hostId,
    required String hostName,
    required String clientId,
    required String clientName,
    required Uint8List? existingPairKey,
    required Uint8List? pairingSecret,
  }) async {
    if (!LanPairingInvite._isPrivateIpv4(address) || port < 1024 || port > 65535) {
      throw const FormatException('只允许连接局域网私有 IPv4 地址和有效端口');
    }
    final normalizedClientId = clientId.replaceAll(RegExp(r'[^A-Za-z0-9]'), '');
    final normalizedHostId = hostId.replaceAll(RegExp(r'[^A-Za-z0-9]'), '');
    if (normalizedClientId.length < 6 || normalizedClientId.length > 64 ||
        normalizedHostId.length < 6 || normalizedHostId.length > 64) {
      throw const FormatException('设备 ID 格式无效');
    }
    LanPairingDiagnostics.record('阶段：开始 TCP Socket.connect');
    final socket = await Socket.connect(address, port, timeout: const Duration(seconds: 5));
    socket.setOption(SocketOption.tcpNoDelay, true);
    try {
      LanPairingDiagnostics.record('阶段：TCP 连接已建立');
      final isPairing = existingPairKey == null;
      LanPairingDiagnostics.record('阶段：开始生成 P-256 ECDH 密钥对');
      final keyPair = await _ecdh.newKeyPair();
      LanPairingDiagnostics.record('阶段：P-256 ECDH 密钥对生成完成');
      final publicKey = await keyPair.extractPublicKey();
      LanPairingDiagnostics.record('阶段：提取本机公钥完成');
      final clientPublic = Uint8List.fromList([4, ...publicKey.x, ...publicKey.y]);
      if (clientPublic.length != 65 || clientPublic[0] != 4) {
        throw StateError('本地 P-256 公钥格式不受支持');
      }
      final clientNonce = _randomBytes(32);
      LanPairingDiagnostics.record('阶段：发送 client_hello');
      await _writePlain(socket, {
        'v': 1,
        'type': 'client_hello',
        'mode': isPairing ? 'pair' : 'paired',
        'device_id': normalizedClientId,
        'device_name': clientName,
        'pub': base64Encode(clientPublic),
        'nonce': base64Encode(clientNonce),
      });
      LanPairingDiagnostics.record('阶段：等待 Windows server_hello');
      final server = await _readPlain(socket);
      LanPairingDiagnostics.record('阶段：收到 Windows server_hello');
      if (server['v'] != 1 || server['type'] != 'server_hello' || server['device_id'] != normalizedHostId) {
        throw const FormatException('电脑端身份校验失败');
      }
      final serverPublic = base64Decode(server['pub'] as String);
      final serverNonce = base64Decode(server['nonce'] as String);
      if (serverPublic.length != 65 || serverPublic[0] != 4 || serverNonce.length != 32) {
        throw const FormatException('电脑端握手数据格式无效');
      }
      final shared = await _ecdh.sharedSecretKey(
        keyPair: keyPair,
        remotePublicKey: EcPublicKey(
          x: serverPublic.sublist(1, 33),
          y: serverPublic.sublist(33, 65),
          type: KeyPairType.p256,
        ),
      );
      final sharedBytes = await shared.extractBytes();
      final seed = isPairing ? pairingSecret! : Uint8List.fromList(existingPairKey);
      final salt = Uint8List.fromList([...seed, ...clientNonce, ...serverNonce]);
      final ids = '$normalizedClientId|$normalizedHostId';
      final authInfo = utf8.encode('${isPairing ? 'osmium-lan-pair-auth-v1|' : 'osmium-lan-session-auth-v1|'}$ids');
      final authKey = await _derive(sharedBytes, salt, authInfo);
      final transcript = _transcript(normalizedClientId, normalizedHostId, clientNonce, serverNonce, clientPublic, serverPublic);
      final clientProof = await _mac(authKey, utf8.encode('$transcript|client'));
      await _writePlain(socket, {'v': 1, 'type': 'client_proof', 'proof': base64Encode(clientProof)});
      final proofResponse = await _readPlain(socket);
      if (proofResponse['v'] != 1 || proofResponse['type'] != 'server_proof') {
        throw const FormatException('电脑端认证响应无效');
      }
      final expectedServerProof = await _mac(authKey, utf8.encode('$transcript|server'));
      final actualServerProof = base64Decode(proofResponse['proof'] as String);
      if (!_constantTimeEquals(expectedServerProof, actualServerProof)) {
        throw const FormatException('电脑端身份认证失败');
      }

      final pairKey = isPairing
          ? await _derive(sharedBytes, salt, _pairSaltInfo)
          : Uint8List.fromList(existingPairKey);
      if (isPairing) await storage.saveLanPairingKey(normalizedHostId, pairKey);
      final sessionKey = await _derive(
        sharedBytes,
        Uint8List.fromList([...pairKey, ...clientNonce, ...serverNonce]),
        _sessionInfo,
      );
      sharedBytes.fillRange(0, sharedBytes.length, 0);
      salt.fillRange(0, salt.length, 0);
      authKey.fillRange(0, authKey.length, 0);
      final c2h = await _derive(sessionKey, Uint8List(0), ascii.encode('osmium-lan-c2h'));
      final h2c = await _derive(sessionKey, Uint8List(0), ascii.encode('osmium-lan-h2c'));
      final channel = LanSecureChannel._(
        socket: socket,
        reader: _readerFor(socket),
        sendKey: c2h,
        receiveKey: h2c,
        isClient: true,
      );
      return LanSecureConnection(
        channel: channel,
        peerDeviceId: normalizedHostId,
        peerDeviceName: server['device_name']?.toString() ?? hostName,
        pairKey: pairKey,
        sessionKey: sessionKey,
        isNewPairing: isPairing,
      );
    } catch (_) {
      await socket.close();
      rethrow;
    }
  }

  Future<Uint8List> _derive(List<int> secret, List<int> salt, List<int> info) async {
    final derived = await _hkdf.deriveKey(
      secretKey: SecretKey(secret),
      nonce: salt,
      info: info,
    );
    return Uint8List.fromList(await derived.extractBytes());
  }

  Future<Uint8List> _mac(List<int> key, List<int> data) async {
    final mac = await _hmac.calculateMac(data, secretKey: SecretKey(key));
    return Uint8List.fromList(mac.bytes);
  }

  Future<Uint8List> deriveMediaAudioKey(Uint8List sessionKey) =>
      _mac(sessionKey, ascii.encode('OSM2-AUDIO-KEY'));

  Future<Uint8List> computeMediaAuthTag(
    Uint8List sessionKey,
    Uint8List sessionToken,
  ) async {
    if (sessionKey.length != 32 || sessionToken.length != 16) {
      throw ArgumentError('LAN media key/token length is invalid');
    }
    return _mac(
      sessionKey,
      ascii.encode('OSMIUM-LAN-UDP-AUTH-V1|${sessionToken.map((b) => b.toRadixString(16).padLeft(2, '0')).join().toUpperCase()}'),
    );
  }

  static bool verifyBytes(List<int> expected, List<int> actual) {
    if (expected.length != actual.length) return false;
    var diff = 0;
    for (var i = 0; i < expected.length; i++) {
      diff |= expected[i] ^ actual[i];
    }
    return diff == 0;
  }

  static bool _constantTimeEquals(List<int> a, List<int> b) {
    if (a.length != b.length) return false;
    var diff = 0;
    for (var i = 0; i < a.length; i++) { diff |= a[i] ^ b[i]; }
    return diff == 0;
  }

  static List<int> _transcript(String clientId, String hostId, List<int> clientNonce,
      List<int> serverNonce, List<int> clientPublic, List<int> serverPublic) => [
    ...utf8.encode('osmium-lan-handshake-v1|$clientId|$hostId|'),
    ...utf8.encode(base64Encode(clientNonce)), 124,
    ...utf8.encode(base64Encode(serverNonce)), 124,
    ...utf8.encode(base64Encode(clientPublic)), 124,
    ...utf8.encode(base64Encode(serverPublic)),
  ];

  static Uint8List _randomBytes(int length) {
    final rnd = Random.secure();
    return Uint8List.fromList(List<int>.generate(length, (_) => rnd.nextInt(256)));
  }

  static Future<void> _writePlain(Socket socket, Map<String, Object?> value) async {
    final data = Uint8List.fromList(utf8.encode(jsonEncode(value)));
    if (data.isEmpty || data.length > 16384) throw const FormatException('LAN 握手消息过大');
    socket.add(_u32(data.length));
    socket.add(data);
    await socket.flush();
  }

  static Future<Map<String, dynamic>> _readPlain(Socket socket) async {
    // The socket reader is retained per connection below by the extension cache.
    final reader = _readerFor(socket);
    final len = _readU32(await reader.readExactly(4));
    if (len < 2 || len > 16384) throw const FormatException('LAN 握手消息长度无效');
    final data = await reader.readExactly(len);
    final decoded = jsonDecode(utf8.decode(data));
    if (decoded is! Map<String, dynamic>) throw const FormatException('LAN 握手 JSON 无效');
    return decoded;
  }

  static final Expando<_SocketReader> _readers = Expando<_SocketReader>('lanHandshakeReaders');
  static _SocketReader _readerFor(Socket socket) => _readers[socket] ??= _SocketReader(socket);
  static Uint8List _u32(int value) => Uint8List(4)..buffer.asByteData().setUint32(0, value, Endian.big);
  static int _readU32(List<int> bytes) => ByteData.sublistView(Uint8List.fromList(bytes)).getUint32(0, Endian.big);
}

class _SocketReader {
  _SocketReader(Socket socket) : _subscription = socket.listen(null) {
    _subscription.onData((data) {
      _chunks.add(Uint8List.fromList(data));
      _pump();
    });
    _subscription.onError((Object error, StackTrace stack) {
      _error = error;
      _pump();
    });
    _subscription.onDone(() {
      _done = true;
      _pump();
    });
  }

  final StreamSubscription<Uint8List> _subscription;
  final List<Uint8List> _chunks = [];
  final List<_ReadRequest> _requests = [];
  int _headOffset = 0;
  bool _done = false;
  Object? _error;

  Future<Uint8List> readExactly(int length) {
    final completer = Completer<Uint8List>();
    _requests.add(_ReadRequest(length, completer));
    _pump();
    return completer.future;
  }

  void _pump() {
    while (_requests.isNotEmpty) {
      final request = _requests.first;
      final available = _chunks.fold<int>(0, (sum, chunk) => sum + chunk.length) - _headOffset;
      if (available < request.length) {
        if (_error != null) {
          request.completer.completeError(_error!);
        } else if (_done) {
          request.completer.completeError(const SocketException('LAN peer disconnected'));
        } else {
          break;
        }
        _requests.removeAt(0);
        continue;
      }
      final result = Uint8List(request.length);
      var targetOffset = 0;
      while (targetOffset < request.length) {
        final chunk = _chunks.first;
        final take = (request.length - targetOffset).clamp(0, chunk.length - _headOffset);
        result.setRange(targetOffset, targetOffset + take, chunk, _headOffset);
        targetOffset += take;
        _headOffset += take;
        if (_headOffset >= chunk.length) {
          _chunks.removeAt(0);
          _headOffset = 0;
        }
      }
      request.completer.complete(result);
      _requests.removeAt(0);
    }
  }

  Future<void> close() async {
    if (_done) return;
    _done = true;
    await _subscription.cancel();
    _error ??= const SocketException('LAN channel closed');
    _pump();
  }
}

class _ReadRequest {
  const _ReadRequest(this.length, this.completer);
  final int length;
  final Completer<Uint8List> completer;
}
