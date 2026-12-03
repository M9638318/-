import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import '../../core/models/account_models.dart';

class SecureStorageService {
  static const _kAccountSessionKey = 'osmium_account_session_v1';
  static const _kLanPairPrefix = 'osmium_lan_pair_v1_';

  final FlutterSecureStorage _storage = const FlutterSecureStorage(
    aOptions: AndroidOptions(encryptedSharedPreferences: true),
  );

  Future<Uint8List?> loadLanPairingKey(String hostDeviceId) async {
    try {
      final value = await _storage.read(key: '$_kLanPairPrefix${_safeId(hostDeviceId)}');
      if (value == null || value.isEmpty) return null;
      final bytes = base64Decode(value);
      return bytes.length == 32 ? Uint8List.fromList(bytes) : null;
    } catch (_) {
      return null;
    }
  }

  Future<void> saveLanPairingKey(String hostDeviceId, List<int> key) async {
    if (key.length != 32) throw ArgumentError('LAN pair key must be 32 bytes');
    await _storage.write(
      key: '$_kLanPairPrefix${_safeId(hostDeviceId)}',
      value: base64Encode(key),
    );
  }

  Future<void> removeLanPairingKey(String hostDeviceId) async {
    await _storage.delete(key: '$_kLanPairPrefix${_safeId(hostDeviceId)}');
  }

  static String _safeId(String value) {
    final id = value.replaceAll(RegExp(r'[^A-Za-z0-9]'), '');
    if (id.length < 6 || id.length > 64) throw ArgumentError('Invalid device id');
    return id;
  }

  Future<AccountSessionData?> loadAccountSession() async {
    try {
      final raw = await _storage.read(key: _kAccountSessionKey);
      if (raw == null || raw.isEmpty) return null;
      final map = jsonDecode(raw) as Map<String, dynamic>;
      return AccountSessionData.fromStoredJson(map);
    } catch (_) {
      return null;
    }
  }

  Future<void> saveAccountSession(AccountSessionData session) async {
    await _storage.write(
      key: _kAccountSessionKey,
      value: jsonEncode(session.toJson()),
    );
  }

  Future<void> clearAccountSession() async {
    await _storage.delete(key: _kAccountSessionKey);
  }
}
