# Osmium LAN Edition — 源码状态

当前源码基于 Phase 4，并加入 Phase 4.1 Connectivity Repair。

**已完成的源码路径：** Windows / Android LAN-only 启动；本机设备发现；Windows TCP 47992 本地配对 broker；二维码一次性邀请；P-256 ECDH、HKDF-SHA256、HMAC 双向认证；AES-256-GCM 控制通道；配对密钥安全存储；原生 LAN IPv4 音视频与输入会话调用路径；Android 分 ABI 构建配置。

**Phase 4.1 连接修复：** 二维码携带全部已监听 IPv4 地址并由 Android 逐一回退；Android 使用每网卡定向 UDP 广播；Windows 网卡变化时重新绑定监听；Windows 设置页增加端口状态与管理员防火墙授权；增加网络诊断脚本和 CI 静态回归门禁。

**未完成的真实验收：** 本地开发环境没有 .NET / Flutter / Dart SDK，也没有 Windows + Android 实机，尚未验证 APK/EXE 编译、真实配对、视频帧、远程输入、音频及断网重连。因此仍是需要 GitHub Actions 构建和设备联测的集成预览版，不应标记为稳定成品。

首次测试请阅读 [`docs/LAN-CONNECTIVITY-TROUBLESHOOTING-CN.md`](docs/LAN-CONNECTIVITY-TROUBLESHOOTING-CN.md)。
