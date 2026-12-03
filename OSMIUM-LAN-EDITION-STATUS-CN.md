# Osmium LAN Edition — 源码状态

当前源码包含 Phase 1 / 2 / 3A 与 Phase 3B 修改。

**当前已实现：** Windows 与 Android 局域网设备发现；LAN-only 发行开关；启动时关闭账号恢复、云信令和在线更新；账号 HTTP 请求本地拦截；远程会话入口失败关闭；原生 LAN transport API 保留；Android API 24+ 与 ABI 拆分配置保留。

**当前未实现：** 安全配对、授权密钥保存、加密会话、防重放、真正的局域网远程输入 / 桌面音视频 session broker。因此本版本不会连接设备，也不会回落云端。

详见 [`docs/OSMIUM-LAN-PHASE3B-CN.md`](docs/OSMIUM-LAN-PHASE3B-CN.md)。
