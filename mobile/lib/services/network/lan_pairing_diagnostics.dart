import 'dart:collection';

/// Secret-safe in-memory diagnostics. Never pass QR payloads or key material.
class LanPairingDiagnostics {
  LanPairingDiagnostics._();

  static final ListQueue<String> _events = ListQueue<String>();
  static const int _maxEvents = 100;

  static void reset() {
    _events.clear();
    record('诊断会话开始');
  }

  static void record(String message) {
    _events.addLast('${DateTime.now().toIso8601String()}  $message');
    while (_events.length > _maxEvents) {
      _events.removeFirst();
    }
  }

  static String exportText() => <String>[
        'Osmium LAN 配对诊断',
        '版本：Phase 4.1 Diagnostic',
        '说明：不包含二维码原文、邀请密钥或授权密钥',
        ..._events,
      ].join('\n');
}
