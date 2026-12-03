# Osmium LAN Edition · Phase 4

本源码包是在 Phase 3B 基础上继续开发的 Windows + Android 纯局域网版本。Mac 工程与 Mac 构建工作流保持原样。

## 目标

- 不依赖账号、云服务器、云信令、STUN/TURN 或云中继。
- Windows 与 Android 通过局域网 IPv4 自动发现、扫码配对并建立加密会话。
- 配对后复用项目现有 C++ 原生音视频和输入控制引擎。
- Android 以 API 24 为最低目标，分别生成 ARM64、ARMv7 和 x86_64 APK。
- Windows 保留完整自包含版本和轻量发布选项。

## 构建

推荐将源码推送到自己的 GitHub 仓库。`.github/workflows/Build Mobile.yml` 和 `Build and Package.yml` 会先运行 LAN-only / Phase 4 静态门禁，再执行对应构建。

Android 可分别构建：

```bash
cd mobile
flutter pub get
flutter analyze --no-pub
flutter build apk --release --target-platform android-arm64
flutter build apk --release --target-platform android-arm
flutter build apk --release --target-platform android-x64
```

Windows 使用仓库中的 `Build and Package.yml`（Windows runner）执行 .NET restore、发布与安装包打包。请优先下载完整自包含构建，不要把 Framework-dependent 轻量包误当成内含全部运行时的版本。

## 重要文档

- `docs/PHASE4-LAN-PROTOCOL-CN.md`：本地配对、密钥协商、控制通道、媒体通道和安全边界。
- `docs/PHASE4-STATUS-AND-TESTS-CN.md`：当前完成情况、已执行检查、未验证项目和真机验收步骤。
- `scripts/Enable-Osmium-LAN-Firewall.ps1`：Windows 局域网防火墙规则辅助脚本。

## Phase 4.1 连接修复

如遇到 Windows 与 Android 无法发现或扫码配对失败，使用 Phase 4.1 Connectivity Repair 版本。该版二维码携带全部已监听 IPv4 地址、Android 发送每网卡定向广播、Windows 网络变化后刷新配对监听，并在 Windows 设置页提供防火墙授权入口。

- `README-PHASE4.1-CONNECTIVITY-FIX-CN.md`：本次连接修复说明。
- `docs/LAN-CONNECTIVITY-TROUBLESHOOTING-CN.md`：Windows/Android 连接排查步骤。
- `scripts/Test-Osmium-LAN.ps1`：Windows 端口、防火墙和网络配置诊断。
- `scripts/verify-lan-connectivity-fix.py`：连接修复静态回归检查。

## 当前状态

核心本地配对与 LAN IPv4 视频/音频/输入会话路径已在源码层接通，并有静态协议向量检查；本次开发环境未安装 .NET / Flutter / Dart SDK，未在此构建 APK/EXE，也未进行实体设备互通测试。因此该版应视为集成预览源码包，构建和真机验收通过后再作为稳定成品发布。
