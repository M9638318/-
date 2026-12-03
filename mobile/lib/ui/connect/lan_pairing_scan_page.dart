import 'dart:async';

import 'package:flutter/material.dart';
import 'package:mobile_scanner/mobile_scanner.dart';

import '../../services/network/lan_pairing_diagnostics.dart';

class LanPairingScanPage extends StatefulWidget {
  const LanPairingScanPage({super.key});

  @override
  State<LanPairingScanPage> createState() => _LanPairingScanPageState();
}

class _LanPairingScanPageState extends State<LanPairingScanPage> {
  final MobileScannerController _scanner = MobileScannerController(
    formats: const [BarcodeFormat.qrCode],
    detectionSpeed: DetectionSpeed.noDuplicates,
  );
  bool _busy = false;
  String? _notice;
  Timer? _noticeTimer;

  @override
  void dispose() {
    _noticeTimer?.cancel();
    _scanner.dispose();
    super.dispose();
  }

  Future<void> _onDetect(BarcodeCapture capture) async {
    if (_busy || !mounted) return;
    LanPairingDiagnostics.record('扫码回调触发');
    final raw = capture.barcodes
        .map((barcode) => barcode.rawValue?.trim())
        .whereType<String>()
        .where((value) => value.startsWith('OSMIUM-LAN1:'))
        .firstOrNull;
    if (raw == null) {
      LanPairingDiagnostics.record('扫码结果不匹配 Osmium 邀请前缀');
      _showNotice('请扫描 Windows 端“局域网设备配对”生成的二维码');
      return;
    }
    _busy = true;
    LanPairingDiagnostics.record('已识别 Osmium 邀请二维码；原文未记录');
    try {
      await _scanner.stop();
      LanPairingDiagnostics.record('相机扫描已停止');
    } catch (error) {
      LanPairingDiagnostics.record('停止相机时发生异常：${error.runtimeType}');
    }
    if (mounted) {
      LanPairingDiagnostics.record('扫码页准备返回配对页面');
      Navigator.of(context).pop(raw);
    } else {
      LanPairingDiagnostics.record('扫码页已卸载，未能返回结果');
    }
  }

  void _showNotice(String text) {
    if (!mounted) return;
    setState(() => _notice = text);
    _noticeTimer?.cancel();
    _noticeTimer = Timer(const Duration(seconds: 2), () {
      if (mounted) setState(() => _notice = null);
    });
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      backgroundColor: Colors.black,
      appBar: AppBar(
        backgroundColor: Colors.black,
        foregroundColor: Colors.white,
        title: const Text('扫描电脑配对二维码'),
      ),
      body: Stack(
        fit: StackFit.expand,
        children: [
          MobileScanner(
            controller: _scanner,
            onDetect: _onDetect,
            errorBuilder: (context, error) => Center(
              child: Padding(
                padding: const EdgeInsets.all(24),
                child: Text(
                  error.errorCode == MobileScannerErrorCode.permissionDenied
                      ? '需要相机权限才能扫描二维码'
                      : '无法启动相机：${error.errorCode}',
                  style: const TextStyle(color: Colors.white),
                  textAlign: TextAlign.center,
                ),
              ),
            ),
          ),
          Align(
            alignment: Alignment.bottomCenter,
            child: SafeArea(
              minimum: const EdgeInsets.all(20),
              child: AnimatedOpacity(
                opacity: _notice == null ? 0 : 1,
                duration: const Duration(milliseconds: 160),
                child: Container(
                  padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
                  decoration: BoxDecoration(
                    color: Colors.black.withValues(alpha: 0.78),
                    borderRadius: BorderRadius.circular(12),
                  ),
                  child: Text(_notice ?? '', style: const TextStyle(color: Colors.white)),
                ),
              ),
            ),
          ),
        ],
      ),
    );
  }
}
