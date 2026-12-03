# Osmium LAN Edition — Phase 3B（离线隔离与失败关闭）

## 本阶段实际改动

Phase 3A 已有 UDP 局域网设备发现，但 Windows / Android 的远程会话仍依赖原版云信令协调链。本阶段优先让 LAN-only 构建在启动和会话入口处真正停止这些云路径，防止“能发现设备”被误认为“已经能远程控制”。

### Windows

- 新增 `OsmiumEditionMode.IsLanOnly` 发行模式开关。
- `EngineService` 启动时仍启动本地 LAN discovery，但不再启动 `SignalingClient`，并停用 token 刷新定时器。
- `SignalingClient.Start()` 在 LAN-only 模式下直接返回。
- `AccountService` 使用本地 `LanOnlyHttpMessageHandler`：所有账号 HTTP 请求在进程内返回 503，不创建网络连接，也不进行 DNS 查询。账号初始化与鉴权入口提前返回。
- `P2PCoordinator.ConnectToRemoteAsync()` 在触碰信令、STUN、TURN 或中继逻辑前失败关闭。
- 更新检查关闭；Windows 账号导航入口隐藏。

### Android

- 增加 `OsmiumConstants.isLanOnlyBuild`。
- 应用启动时不恢复账号登录态、不启动云信令、不启动 token 刷新或在线状态定时器。
- `AccountService` 的 Dio 请求在发出网络请求前被拦截并取消。
- Signaling、更新检查和远程 session controller 都在入口处失败关闭。设备发现 UI 仍展示 LAN peers。
- 移除 OAuth / QR 登录 deep-link intent filter；“我的”页账号登录卡片被本地 LAN 状态卡片替代。LAN socket 仍需要 Android `INTERNET` 权限；这不表示应用会访问互联网。

### CI 与检查

- Windows 构建工作流与 Android 工作流均执行 `scripts/verify-lan-only.py` 静态门禁。
- 该检查确认发行开关、账号网络硬拦截、信令启动跳过、远程会话失败关闭与更新禁用代码仍存在。
- 保留 Phase 3A 的 Android ABI 拆分、最低 API 24、原生 LAN transport 入口和 Windows 完整 / 轻量发布配置。

## 非本阶段完成的能力（重要）

本阶段**不是可用的离线远程控制成品**。当前仍未完成：

1. Windows 与 Android 共用的本地配对协议（短时验证码 / QR、双方确认、撤销与授权持久化）。
2. X25519 / ECDH + HKDF + AEAD 的已审查密钥协商、消息认证与防重放会话层。
3. 将局域网发现结果交给本地 session broker，并把 `Osmium_CreateLanTransport` / `TransportRoute::LanIPv4` 接入现有音视频 session coordinator。
4. Android 到 Windows 的端到端输入控制、视频、音频和重连测试。
5. 真实断网、客户端隔离、多网卡 / VPN、IPv4 / IPv6、睡眠恢复测试。

因此当前 UI 会明确说明：**已发现 LAN 设备；本地安全配对与媒体会话尚未接通**。连接入口保持禁用，不会暗中回落到公网方案。这是有意的 fail-closed 行为。

## 构建和验证状态

当前交付是在源码层应用的 Phase 3B 补丁。生成环境没有安装 .NET SDK、Flutter SDK 或 Dart SDK，因此本次没有执行 Windows / Android 编译，也没有生成可安装 EXE / APK。请通过仓库 GitHub Actions 构建实际产物；工作流静态门禁通过不等于跨平台编译通过。

建议构建：

- Windows：`.github/workflows/Build and Package.yml`
- Android：`.github/workflows/Build Mobile.yml`
- Mac：不属于 LAN Edition 变更范围；`mac/` 与 Mac workflow 应保持原样。

## 本地静态检查

在仓库根目录运行：

```bash
python3 scripts/verify-lan-only.py
```

检查脚本只验证源代码门禁，不代替构建、网络抓包或安全审计。

## 字体子集说明

Phase 3B 更新了两个子集字体，以纳入本阶段新增的界面 / 错误提示文字；字体构建脚本也扩展为扫描原生 C/C++ 源文件。当前 Android MiSans 子集约 254 KB，Windows 中文字体子集约 263 KB。静态字符覆盖检查发现少量控制字符、不可见字符和符号字形不在子集中；这些字形依赖系统字体回退。由于当前环境没有 Flutter / Windows SDK，本次没有进行设备渲染截图验证。若后续 UI 出现方框字，应将缺失字符追加到 `scripts/font-subset-extra.txt`，用原版字体重新运行 `scripts/subset-fonts.py`，并回归检查各语言界面。
