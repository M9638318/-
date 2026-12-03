import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_miuix/miuix.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/models/device_identity.dart';
import '../../core/constants/osmium_constants.dart';
import '../../core/models/osmium_settings.dart';
import '../../core/theme/osmium_motion.dart';
import '../../core/theme/osmium_theme.dart';
import '../../services/session/remote_session_controller.dart';
import '../../services/network/lan_pairing_diagnostics.dart';
import '../../state/app_controller.dart';
import 'lan_pairing_scan_page.dart';
import '../shared/home_widgets.dart';
import '../shared/session_launcher.dart';
import '../widgets/osmium_motion_widgets.dart';

class ConnectTab extends ConsumerStatefulWidget {
  const ConnectTab({
    super.key,
    required this.onConnect,
    required this.bottomInset,
  });

  final SessionLauncher onConnect;
  final double bottomInset;

  @override
  ConsumerState<ConnectTab> createState() => _ConnectTabState();
}

class _ConnectTabState extends ConsumerState<ConnectTab> {
  final _deviceIdCtrl = TextEditingController();
  final _accessCodeCtrl = TextEditingController();
  final _deviceIdShake = GlobalKey<OsmiumShakeState>();
  final _connectButtonKey = GlobalKey();
  final Map<String, GlobalKey> _historyKeys = {};
  bool _scrolled = false;
  bool _viewOnly = false;
  bool _obscureAccess = true;
  bool _formattingDeviceId = false;
  bool _formattingAccessCode = false;
  bool _launching = false;
  String? _error;

  GlobalKey _historyKey(String deviceId) =>
      _historyKeys.putIfAbsent(deviceId, GlobalKey.new);

  @override
  void initState() {
    super.initState();
    _deviceIdCtrl.addListener(_formatDeviceIdField);
    _accessCodeCtrl.addListener(_normalizeAccessCodeField);
  }

  @override
  void dispose() {
    _deviceIdCtrl.removeListener(_formatDeviceIdField);
    _accessCodeCtrl.removeListener(_normalizeAccessCodeField);
    _deviceIdCtrl.dispose();
    _accessCodeCtrl.dispose();
    super.dispose();
  }

  void _formatDeviceIdField() {
    if (_formattingDeviceId) return;
    final digits = DeviceIdentity.normalizeDeviceId(_deviceIdCtrl.text);
    final clipped = digits.length > 9 ? digits.substring(0, 9) : digits;
    final formatted = DeviceIdentity.formatDeviceId(clipped);
    if (_deviceIdCtrl.text != formatted) {
      _formattingDeviceId = true;
      _deviceIdCtrl.value = TextEditingValue(
        text: formatted,
        selection: TextSelection.collapsed(offset: formatted.length),
      );
      _formattingDeviceId = false;
    }
    if (!mounted) return;
    setState(() {
      if (_error != null && clipped.length == 9) _error = null;
    });
  }

  void _normalizeAccessCodeField() {
    if (_formattingAccessCode) return;
    final current = _accessCodeCtrl.text;
    final normalized = current.toUpperCase();
    if (normalized != current) {
      _formattingAccessCode = true;
      final offset = _accessCodeCtrl.selection.baseOffset.clamp(
        0,
        normalized.length,
      );
      _accessCodeCtrl.value = TextEditingValue(
        text: normalized,
        selection: TextSelection.collapsed(offset: offset),
      );
      _formattingAccessCode = false;
    }
    if (!mounted) return;
    setState(() {});
  }

  Future<void> _pasteDeviceId() async {
    final data = await Clipboard.getData(Clipboard.kTextPlain);
    final text = data?.text ?? '';
    final digits = DeviceIdentity.normalizeDeviceId(text);
    if (digits.isNotEmpty) {
      final clipped = digits.length > 9 ? digits.substring(0, 9) : digits;
      _deviceIdCtrl.text = DeviceIdentity.formatDeviceId(clipped);
    }
  }

  void _connectNow() {
    if (_launching) return;
    final digits = DeviceIdentity.normalizeDeviceId(_deviceIdCtrl.text);
    if (digits.length != 9) {
      HapticFeedback.mediumImpact();
      _deviceIdShake.currentState?.shake();
      setState(() => _error = '请输入9位设备码');
      return;
    }
    final app = ref.read(appControllerProvider);
    final matched = app.accountDevices
        .where((d) => d.deviceId == digits)
        .firstOrNull;
    final accessCode = DeviceIdentity.normalizeAccessCode(_accessCodeCtrl.text);
    final sameAccount = matched != null && accessCode.isEmpty;

    _launch(
      SessionConnectRequest(
        targetDeviceId: digits,
        targetDeviceName:
            matched?.displayName ?? DeviceIdentity.formatDeviceId(digits),
        accessCode: accessCode,
        sameAccount: sameAccount,
        viewOnly: _viewOnly,
      ),
      sourceKey: _connectButtonKey,
    );
  }

  void _connectHistory(ConnectionHistoryEntry entry) {
    if (_launching) return;
    _deviceIdCtrl.text = DeviceIdentity.formatDeviceId(entry.deviceId);
    _accessCodeCtrl.text = entry.savedAccessCode;
    _launch(
      SessionConnectRequest(
        targetDeviceId: entry.deviceId,
        targetDeviceName: entry.deviceName,
        accessCode: entry.savedAccessCode,
        sameAccount: entry.sameAccount,
        viewOnly: _viewOnly,
      ),
      sourceKey: _historyKey(entry.deviceId),
    );
  }

  void _launch(SessionConnectRequest request, {GlobalKey? sourceKey}) {
    setState(() => _launching = true);
    widget.onConnect(request, sourceKey: sourceKey);
    Future<void>.delayed(OsmiumMotion.containerTransform).then((_) {
      if (mounted) setState(() => _launching = false);
    });
  }


  Future<void> _scanAndPairLan(AppController app) async {
    LanPairingDiagnostics.reset();
    LanPairingDiagnostics.record('打开 Android 内置扫码页面');
    String? invite;
    try {
      invite = await Navigator.of(context).push<String>(
        MaterialPageRoute(builder: (_) => const LanPairingScanPage()),
      );
    } catch (error) {
      LanPairingDiagnostics.record('扫码页面异常：${error.runtimeType}: $error');
      if (mounted) await _showLanPairingDiagnostics('扫码页面发生异常');
      return;
    }

    if (!mounted) {
      LanPairingDiagnostics.record('配对页面已卸载，无法继续处理扫码结果');
      return;
    }
    if (invite == null) {
      LanPairingDiagnostics.record('扫码页面返回 null（没有交付二维码结果）');
      await _showLanPairingDiagnostics('没有收到扫码结果');
      return;
    }
    if (invite.isEmpty) {
      LanPairingDiagnostics.record('扫码页面返回空字符串');
      await _showLanPairingDiagnostics('收到的扫码内容为空');
      return;
    }

    LanPairingDiagnostics.record(
      '配对页面已收到扫码结果；长度：${invite.length}；前缀匹配：${invite.startsWith('OSMIUM-LAN1:')}',
    );
    try {
      LanPairingDiagnostics.record('开始调用局域网安全配对流程');
      final peerName = await app.pairLanInvitation(invite);
      LanPairingDiagnostics.record('配对流程成功');
      if (!mounted) return;
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(content: Text('已安全配对：$peerName。电脑已保存此手机的授权密钥。')),
      );
    } catch (error) {
      LanPairingDiagnostics.record('配对失败：${error.runtimeType}: $error');
      if (!mounted) return;
      await _showLanPairingDiagnostics('局域网配对失败');
    }
  }

  Future<void> _showLanPairingDiagnostics(String title) async {
    if (!mounted) return;
    final details = LanPairingDiagnostics.exportText();
    await showDialog<void>(
      context: context,
      builder: (dialogContext) => AlertDialog(
        title: Text(title),
        content: SingleChildScrollView(child: SelectableText(details)),
        actions: [
          TextButton(
            onPressed: () async {
              await Clipboard.setData(ClipboardData(text: details));
              if (!dialogContext.mounted) return;
              Navigator.of(dialogContext).pop();
              if (!mounted) return;
              ScaffoldMessenger.of(context).showSnackBar(
                const SnackBar(content: Text('诊断信息已复制；内容不包含配对密钥')),
              );
            },
            child: const Text('复制诊断信息'),
          ),
          TextButton(
            onPressed: () => Navigator.of(dialogContext).pop(),
            child: const Text('关闭'),
          ),
        ],
      ),
    );
  }

  Widget _buildLanOnlyPage(BuildContext context, AppController app) {
    final colors = MiuixTheme.of(context).colors;
    final topPad = MediaQuery.paddingOf(context).top;
    return MiuixScaffold(
      content: (_) => Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 720),
          child: ListView(
            padding: EdgeInsets.fromLTRB(16, topPad + OsmiumTopHeader.barHeight + 12, 16, widget.bottomInset + 24),
            children: [
              Text('局域网设备', style: Theme.of(context).textTheme.headlineSmall),
              const SizedBox(height: 8),
              Text('Osmium LAN Edition · 不需要账号、云服务器或互联网。', style: TextStyle(color: colors.onSurfaceVariantSummary)),
              const SizedBox(height: 16),
              OsmiumSurfaceCard(
                padding: const EdgeInsets.all(16),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    const Text('安全配对', style: TextStyle(fontWeight: FontWeight.w700)),
                    const SizedBox(height: 6),
                    Text('先在 Windows Osmium 的设置页生成配对二维码，再用这里扫描。首次配对需要在电脑端手动确认。', style: TextStyle(color: colors.onSurfaceVariantSummary)),
                    const SizedBox(height: 12),
                    FilledButton.icon(
                      onPressed: () => _scanAndPairLan(app),
                      icon: const Icon(Icons.qr_code_scanner_rounded),
                      label: const Text('扫描 Windows 配对二维码'),
                    ),
                  ],
                ),
              ),
              const SizedBox(height: 12),
              OsmiumSurfaceCard(
                padding: const EdgeInsets.all(16),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    Row(children: [
                      const Icon(Icons.wifi_tethering_rounded),
                      const SizedBox(width: 8),
                      Expanded(child: Text('附近的 Osmium 设备', style: Theme.of(context).textTheme.titleMedium)),
                      Text('${app.lanPeers.length}', style: Theme.of(context).textTheme.titleMedium),
                    ]),
                    const SizedBox(height: 12),
                    if (app.lanDiscoveryError != null)
                      Text('局域网发现启动失败：${app.lanDiscoveryError}', style: TextStyle(color: Theme.of(context).colorScheme.error)),
                    if (app.lanPeers.isEmpty && app.lanDiscoveryError == null)
                      Text('正在搜索同一 Wi-Fi / 有线网络中的设备。请确认路由器没有启用客户端隔离。', style: TextStyle(color: colors.onSurfaceVariantSummary)),
                    for (final peer in app.lanPeers) ...[
                      const Divider(height: 18),
                      Row(children: [
                        const Icon(Icons.desktop_windows_rounded, size: 22),
                        const SizedBox(width: 10),
                        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                          Text(peer.deviceName, style: const TextStyle(fontWeight: FontWeight.w600)),
                          Text('${peer.address} · ${peer.platform}', style: TextStyle(fontSize: 12, color: colors.onSurfaceVariantSummary)),
                        ])),
                        if (peer.platform == 'windows')
                          FutureBuilder<bool>(
                            future: app.hasLanPairing(peer.deviceId),
                            builder: (context, snapshot) {
                              final paired = snapshot.data == true;
                              return FilledButton.tonal(
                                onPressed: paired && !_launching ? () => _launch(SessionConnectRequest(
                                  targetDeviceId: peer.deviceId,
                                  targetDeviceName: peer.deviceName,
                                  targetAddress: peer.address,
                                  clientDeviceId: app.identity.deviceId,
                                  clientDeviceName: app.identity.deviceName,
                                )) : null,
                                child: Text(snapshot.connectionState != ConnectionState.done ? '检查授权' : paired ? '连接' : '先配对'),
                              );
                            },
                          )
                        else
                          const Text('仅发现', style: TextStyle(fontSize: 12)),
                      ]),
                    ],
                  ],
                ),
              ),
              const SizedBox(height: 12),
              OsmiumSurfaceCard(
                padding: const EdgeInsets.all(16),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  const Text('当前构建状态', style: TextStyle(fontWeight: FontWeight.w600)),
                  const SizedBox(height: 8),
                  Text('账号登录、云信令、STUN/TURN、云中继和在线更新已关闭。已接通一次性二维码配对、双向密钥证明、DPAPI / Android 安全存储、AES-256-GCM 控制通道，以及原生 LAN IPv4 视频/音频/输入会话路径。首次连接需 Windows 本机确认；音频受 Android 版本和设备支持影响。当前源码已做静态协议测试，但尚未在真实 Windows 与手机之间完成设备联测。', style: TextStyle(color: colors.onSurfaceVariantSummary)),
                ]),
              ),
            ],
          ),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final app = ref.watch(appControllerProvider);
    if (OsmiumConstants.isLanOnlyBuild) {
      return _buildLanOnlyPage(context, app);
    }
    final theme = MiuixTheme.of(context);
    final colors = theme.colors;
    final isDark = theme.brightness == Brightness.dark;
    final topPad = MediaQuery.paddingOf(context).top;
    final headerHeight = topPad + OsmiumTopHeader.barHeight;
    final keyboardInset = MediaQuery.viewInsetsOf(context).bottom;
    final scrollBottom = keyboardInset > 0 ? 20.0 : widget.bottomInset + 24;

    final digits = DeviceIdentity.normalizeDeviceId(_deviceIdCtrl.text);
    final matched = digits.length == 9
        ? app.accountDevices.where((d) => d.deviceId == digits).firstOrNull
        : null;
    final accessCodeEmpty = DeviceIdentity.normalizeAccessCode(
      _accessCodeCtrl.text,
    ).isEmpty;
    final sameAccount = matched != null && accessCodeEmpty;
    final encryptionOn =
        app.signaling.encryptionRequired || app.settings.enableEncryption;

    return MiuixScaffold(
      content: (_) {
        return Stack(
          children: [
            Padding(
              padding: EdgeInsets.only(bottom: keyboardInset),
              child: NotificationListener<ScrollNotification>(
                onNotification: (n) {
                  if (n.metrics.axis == Axis.vertical) {
                    final next = n.metrics.pixels > 4;
                    if (next != _scrolled) {
                      setState(() => _scrolled = next);
                    }
                  }
                  return false;
                },
                child: Center(
                  child: ConstrainedBox(
                    constraints: const BoxConstraints(maxWidth: 720),
                    child: ListView(
                      keyboardDismissBehavior:
                          ScrollViewKeyboardDismissBehavior.onDrag,
                      physics: const AlwaysScrollableScrollPhysics(
                        parent: BouncingScrollPhysics(),
                      ),
                      padding: EdgeInsets.fromLTRB(
                        16,
                        headerHeight + 8,
                        16,
                        scrollBottom,
                      ),
                      children: [
                        OsmiumSurfaceCard(
                          padding: const EdgeInsets.all(16),
                          child: Column(
                            crossAxisAlignment: CrossAxisAlignment.stretch,
                            children: [
                              OsmiumShake(
                                key: _deviceIdShake,
                                child: MiuixTextField(
                                  cornerRadius:
                                      OsmiumFieldDefaults.cornerRadius,
                                  controller: _deviceIdCtrl,
                                  label: '9位设备码',
                                  singleLine: true,
                                  keyboardType: TextInputType.number,
                                  textInputAction: TextInputAction.next,
                                  insideMargin: const EdgeInsets.symmetric(
                                    horizontal: 12,
                                    vertical: 11,
                                  ),
                                  textStyle: OsmiumTheme.monoStyle(
                                    fontSize: 20,
                                    fontWeight: FontWeight.w600,
                                    letterSpacing: 1.8,
                                    color: colors.onSurface,
                                  ),
                                  trailingIcon: Row(
                                    mainAxisSize: MainAxisSize.min,
                                    children: [
                                      MiuixIconButton(
                                        onPressed: _pasteDeviceId,
                                        minWidth: 34,
                                        minHeight: 34,
                                        child: Icon(
                                          Icons.content_paste_rounded,
                                          size: 18,
                                          color: colors.onSurfaceVariantSummary,
                                        ),
                                      ),
                                      if (_deviceIdCtrl.text.isNotEmpty)
                                        MiuixIconButton(
                                          onPressed: () {
                                            _deviceIdCtrl.clear();
                                            OsmiumHaptics.selection();
                                          },
                                          minWidth: 34,
                                          minHeight: 34,
                                          child: Icon(
                                            Icons.close_rounded,
                                            size: 18,
                                            color:
                                                colors.onSurfaceVariantSummary,
                                          ),
                                        ),
                                    ],
                                  ),
                                ),
                              ),
                              const SizedBox(height: 12),
                              MiuixTextField(
                                cornerRadius: OsmiumFieldDefaults.cornerRadius,
                                insideMargin:
                                    OsmiumFieldDefaults.floatingMargin,
                                controller: _accessCodeCtrl,
                                label: '访问密码',
                                singleLine: true,
                                obscureText: _obscureAccess,
                                textCapitalization:
                                    TextCapitalization.characters,
                                textInputAction: TextInputAction.done,
                                onSubmitted: (_) => _connectNow(),
                                textStyle: OsmiumTheme.monoStyle(
                                  fontSize: 16,
                                  fontWeight: FontWeight.w500,
                                  letterSpacing: 1.2,
                                  color: colors.onSurface,
                                ),
                                trailingIcon: MiuixIconButton(
                                  onPressed: () {
                                    setState(
                                      () => _obscureAccess = !_obscureAccess,
                                    );
                                    OsmiumHaptics.selection();
                                  },
                                  minWidth: 34,
                                  minHeight: 34,
                                  child: Icon(
                                    _obscureAccess
                                        ? Icons.visibility_off_outlined
                                        : Icons.visibility_outlined,
                                    size: 18,
                                    color: colors.onSurfaceVariantSummary,
                                  ),
                                ),
                              ),
                              const SizedBox(height: 14),
                              Row(
                                children: [
                                  _ViewOnlyChip(
                                    selected: _viewOnly,
                                    onTap: () {
                                      OsmiumHaptics.selection();
                                      setState(() => _viewOnly = !_viewOnly);
                                    },
                                  ),
                                  const Spacer(),
                                  if (sameAccount) ...[
                                    OsmiumStatusPill(
                                      label: '免密',
                                      icon: Icons.lock_open_rounded,
                                      background: colors.tertiaryContainer,
                                      foreground: colors.onTertiaryContainer,
                                    ),
                                    const SizedBox(width: 8),
                                  ],
                                  Tooltip(
                                    message: encryptionOn
                                        ? '端到端加密已开启'
                                        : '端到端加密已关闭',
                                    child: OsmiumIconTile(
                                      icon: encryptionOn
                                          ? Icons.lock_rounded
                                          : Icons.lock_open_rounded,
                                      size: 34,
                                      radius: 11,
                                      background: encryptionOn
                                          ? colors.tertiaryContainer
                                          : OsmiumColors.warnBg(isDark),
                                      foreground: encryptionOn
                                          ? colors.onTertiaryContainer
                                          : OsmiumColors.warnFg(isDark),
                                    ),
                                  ),
                                ],
                              ),
                              OsmiumAnimatedReveal(
                                visible: _error != null,
                                child: Padding(
                                  padding: const EdgeInsets.only(top: 12),
                                  child: Container(
                                    padding: const EdgeInsets.symmetric(
                                      horizontal: 12,
                                      vertical: 8,
                                    ),
                                    decoration: BoxDecoration(
                                      color: OsmiumColors.dangerBg(isDark),
                                      borderRadius: BorderRadius.circular(12),
                                    ),
                                    child: MiuixText(
                                      _error ?? '请输入9位设备码',
                                      style: theme.textStyles.body2,
                                      color: OsmiumColors.dangerFg(isDark),
                                    ),
                                  ),
                                ),
                              ),
                              const SizedBox(height: 16),
                              SizedBox(
                                key: _connectButtonKey,
                                width: double.infinity,
                                child: MiuixButton(
                                  onPressed: _connectNow,
                                  colors:
                                      MiuixButtonDefaults.buttonColorsPrimary(
                                        context,
                                      ),
                                  minWidth: 0,
                                  minHeight: 44,
                                  child: AnimatedSwitcher(
                                    duration: OsmiumMotion.durationOr(
                                      context,
                                      OsmiumMotion.small,
                                    ),
                                    switchInCurve:
                                        MiuixMotion.standardDecelerate,
                                    switchOutCurve:
                                        MiuixMotion.standardAccelerate,
                                    transitionBuilder: (child, animation) =>
                                        FadeTransition(
                                          opacity: animation,
                                          child: ScaleTransition(
                                            scale: Tween<double>(
                                              begin: 0.9,
                                              end: 1,
                                            ).animate(animation),
                                            child: child,
                                          ),
                                        ),
                                    child: _launching
                                        ? SizedBox(
                                            key: const ValueKey('launching'),
                                            width: 20,
                                            height: 20,
                                            child: CircularProgressIndicator(
                                              strokeWidth: 2.2,
                                              color: colors.onPrimary,
                                            ),
                                          )
                                        : Row(
                                            key: const ValueKey('idle'),
                                            mainAxisSize: MainAxisSize.min,
                                            children: [
                                              Icon(
                                                Icons.bolt_rounded,
                                                size: 19,
                                                color: colors.onPrimary,
                                              ),
                                              const SizedBox(width: 6),
                                              const Text(
                                                '立即连接',
                                                style: TextStyle(
                                                  fontSize: 16,
                                                  fontWeight: FontWeight.w600,
                                                ),
                                              ),
                                            ],
                                          ),
                                  ),
                                ),
                              ),
                            ],
                          ),
                        ),
                        const SizedBox(height: 14),
                        const OsmiumSectionHeader('局域网设备'),
                        OsmiumSurfaceCard(
                          padding: const EdgeInsets.all(14),
                          child: Column(
                            crossAxisAlignment: CrossAxisAlignment.stretch,
                            children: [
                              Row(
                                children: [
                                  Icon(
                                    Icons.wifi_tethering_rounded,
                                    size: 19,
                                    color: colors.primary,
                                  ),
                                  const SizedBox(width: 8),
                                  Expanded(
                                    child: Text(
                                      app.lanPeers.isEmpty
                                          ? '正在搜索同一局域网中的 Osmium 设备'
                                          : '发现 ${app.lanPeers.length} 台局域网设备',
                                      style: theme.textStyles.body2,
                                    ),
                                  ),
                                  if (app.lanDiscoveryError == null)
                                    Icon(
                                      Icons.radar_rounded,
                                      size: 17,
                                      color: colors.onSurfaceVariantSummary,
                                    ),
                                ],
                              ),
                              if (app.lanDiscoveryError != null) ...[
                                const SizedBox(height: 8),
                                Text(
                                  '局域网发现暂不可用：${app.lanDiscoveryError}',
                                  style: theme.textStyles.footnote1
                                      .copyWith(color: OsmiumColors.dangerFg(isDark)),
                                ),
                              ] else if (app.lanPeers.isNotEmpty) ...[
                                const SizedBox(height: 10),
                                for (int i = 0; i < app.lanPeers.length; i++) ...[
                                  if (i > 0) const OsmiumCardDivider(),
                                  Row(
                                    children: [
                                      Icon(
                                        app.lanPeers[i].platform == 'windows'
                                            ? Icons.computer_rounded
                                            : Icons.phone_android_rounded,
                                        size: 20,
                                        color: colors.onSurfaceVariantSummary,
                                      ),
                                      const SizedBox(width: 10),
                                      Expanded(
                                        child: Column(
                                          crossAxisAlignment: CrossAxisAlignment.start,
                                          children: [
                                            Text(
                                              app.lanPeers[i].deviceName,
                                              style: theme.textStyles.body2,
                                            ),
                                            Text(
                                              '${app.lanPeers[i].address} · ${app.lanPeers[i].platform}',
                                              style: theme.textStyles.footnote1
                                                  .copyWith(color: colors.onSurfaceVariantSummary),
                                            ),
                                          ],
                                        ),
                                      ),
                                      const Icon(
                                        Icons.wifi_rounded,
                                        size: 17,
                                      ),
                                    ],
                                  ),
                                ],
                                const SizedBox(height: 10),
                                Text(
                                  '当前版本已实现设备发现；局域网配对和离线串流仍在开发中。',
                                  style: theme.textStyles.footnote1
                                      .copyWith(color: colors.onSurfaceVariantSummary),
                                ),
                              ] else ...[
                                const SizedBox(height: 6),
                                Text(
                                  '请确认设备连接到同一 Wi-Fi / 有线网络，且路由器未启用客户端隔离。',
                                  style: theme.textStyles.footnote1
                                      .copyWith(color: colors.onSurfaceVariantSummary),
                                ),
                              ],
                            ],
                          ),
                        ),
                        if (app.history.isNotEmpty) ...[
                          const OsmiumSectionHeader('最近连接'),
                          OsmiumSurfaceCard(
                            child: Column(
                              children: [
                                for (
                                  int i = 0;
                                  i < app.history.length;
                                  i++
                                ) ...[
                                  if (i > 0) const OsmiumCardDivider(),
                                  Builder(
                                    builder: (_) {
                                      final entry = app.history[i];
                                      final matched = app.accountDevices
                                          .where(
                                            (d) =>
                                                d.deviceId == entry.deviceId,
                                          )
                                          .firstOrNull;
                                      return _HistoryRow(
                                        key: _historyKey(entry.deviceId),
                                        entry: entry,
                                        wallpaperPath: app.wallpaperPathFor(
                                          entry.deviceId,
                                        ),
                                        offline:
                                            matched != null &&
                                            !matched.isOnline,
                                        onTap: () => _connectHistory(entry),
                                        onDelete: () => app.removeHistoryEntry(
                                          entry.deviceId,
                                        ),
                                      );
                                    },
                                  ),
                                ],
                              ],
                            ),
                          ),
                        ],
                      ],
                    ),
                  ),
                ),
              ),
            ),
            Positioned(
              top: 0,
              left: 0,
              right: 0,
              child: OsmiumTopHeader(title: '连接', scrolled: _scrolled),
            ),
          ],
        );
      },
    );
  }
}

class _ViewOnlyChip extends StatelessWidget {
  const _ViewOnlyChip({required this.selected, required this.onTap});

  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final colors = MiuixTheme.of(context).colors;
    final background = selected ? colors.primary : colors.secondaryContainer;
    final foreground = selected
        ? colors.onPrimary
        : colors.onSecondaryContainer;
    final reduced = OsmiumMotion.reduced(context);

    return MiuixPressable(
      onPressed: onTap,
      borderRadius: BorderRadius.circular(999),
      feedbackType: MiuixPressFeedbackType.sink,
      sinkAmount: 0.96,
      child: TweenAnimationBuilder<double>(
        key: ValueKey(selected),
        tween: Tween<double>(begin: reduced ? 1 : 0.92, end: 1),
        duration: reduced ? Duration.zero : const Duration(milliseconds: 300),
        curve: SpringCurve(damping: 0.55, response: 0.3),
        builder: (context, scale, child) =>
            Transform.scale(scale: scale, child: child),
        child: AnimatedContainer(
          duration: OsmiumMotion.durationOr(context, OsmiumMotion.small),
          curve: MiuixMotion.standardDecelerate,
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
          decoration: ShapeDecoration(
            color: background,
            shape: const StadiumBorder(),
          ),
          child: Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              Icon(
                selected ? Icons.visibility_rounded : Icons.visibility_outlined,
                size: 16,
                color: foreground,
              ),
              const SizedBox(width: 6),
              Text(
                '仅观看',
                style: TextStyle(
                  fontFamily: OsmiumTheme.fontFamily,
                  fontSize: 13,
                  fontWeight: FontWeight.w600,
                  color: foreground,
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _HistoryRow extends StatefulWidget {
  const _HistoryRow({
    super.key,
    required this.entry,
    this.wallpaperPath,
    this.offline = false,
    required this.onTap,
    required this.onDelete,
  });

  final ConnectionHistoryEntry entry;
  final String? wallpaperPath;
  final bool offline;
  final VoidCallback onTap;
  final VoidCallback onDelete;

  @override
  State<_HistoryRow> createState() => _HistoryRowState();
}

class _HistoryRowState extends State<_HistoryRow> {
  bool _removing = false;

  void _delete() {
    if (_removing) return;
    OsmiumHaptics.selection();
    setState(() => _removing = true);
  }

  @override
  Widget build(BuildContext context) {
    final theme = MiuixTheme.of(context);
    final colors = theme.colors;
    final entry = widget.entry;
    final offline = widget.offline;
    final hasWallpaper =
        widget.wallpaperPath != null && widget.wallpaperPath!.isNotEmpty;

    Widget buildFallbackIcon() => OsmiumIconTile(
      icon: Icons.desktop_windows_rounded,
      size: 40,
      radius: 12,
      background: offline
          ? colors.onSurface.withValues(alpha: 0.08)
          : colors.secondaryContainer,
      foreground: offline
          ? colors.onSurfaceVariantSummary.withValues(alpha: 0.72)
          : colors.onSecondaryContainer,
    );

    Widget leading = hasWallpaper
        ? ClipRRect(
            borderRadius: BorderRadius.circular(10),
            child: Image.file(
              File(widget.wallpaperPath!),
              width: 44,
              height: 36,
              fit: BoxFit.cover,
              gaplessPlayback: true,
              errorBuilder: (_, _, _) => buildFallbackIcon(),
            ),
          )
        : buildFallbackIcon();

    if (offline && hasWallpaper) {
      leading = ColorFiltered(
        colorFilter: OsmiumColors.grayscaleFilter,
        child: Opacity(opacity: 0.78, child: leading),
      );
    }

    return OsmiumCollapse(
      collapsed: _removing,
      onCollapsed: widget.onDelete,
      child: MiuixPressable(
        onPressed: widget.onTap,
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 12, 8, 12),
          child: Row(
            children: [
              leading,
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    MiuixText(
                      entry.deviceName,
                      style: offline
                          ? theme.textStyles.body1.copyWith(
                              color: colors.onSurfaceVariantSummary,
                            )
                          : theme.textStyles.body1,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                    ),
                    const SizedBox(height: 3),
                    Row(
                      children: [
                        Flexible(
                          child: Text(
                            DeviceIdentity.formatDeviceId(entry.deviceId),
                            maxLines: 1,
                            overflow: TextOverflow.ellipsis,
                            style: OsmiumTheme.monoStyle(
                              fontSize: 12,
                              color: offline
                                  ? colors.onSurfaceVariantSummary.withValues(
                                      alpha: 0.72,
                                    )
                                  : colors.onSurfaceVariantSummary,
                            ),
                          ),
                        ),
                        if (entry.sameAccount) ...[
                          const SizedBox(width: 8),
                          OsmiumStatusPill(
                            label: '免密',
                            icon: Icons.lock_open_rounded,
                            background: offline
                                ? colors.onSurface.withValues(alpha: 0.08)
                                : colors.tertiaryContainer,
                            foreground: offline
                                ? colors.onSurfaceVariantSummary.withValues(
                                    alpha: 0.78,
                                  )
                                : colors.onTertiaryContainer,
                            fontSize: 10,
                          ),
                        ],
                      ],
                    ),
                  ],
                ),
              ),
              Tooltip(
                message: '删除记录',
                child: MiuixIconButton(
                  onPressed: _delete,
                  minWidth: 36,
                  minHeight: 36,
                  child: Icon(
                    Icons.close_rounded,
                    size: 18,
                    color: colors.onSurfaceVariantSummary,
                  ),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
