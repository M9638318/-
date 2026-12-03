# Osmium LAN Edition · Phase 4 实现状态与测试说明

## 本阶段已接通的源码路径

- Windows：局域网 IPv4 发现、TCP 47992 本地配对 broker、一次性邀请、P-256 ECDH / HKDF / HMAC 双向认证、Windows DPAPI 配对密钥存储、配对批准弹窗、配对设备撤销 UI。
- Android：二维码扫描、同一握手协议、Android 安全存储、已配对设备连接、LAN-only 启动路径。
- 控制通道：TCP AES-256-GCM，方向独立密钥，序号/AAD/nonce 绑定，严格防重放与乱序检查。
- 媒体通道：主机生成一次性媒体 token；双方接通原生 LAN IPv4 UDP 创建、候选交换、直连、媒体鉴权、AES-GCM 加密；仅接受 LAN IPv4 路由。
- 远控路径：复用原生屏幕捕获、视频编解码、Android Surface 渲染、输入事件和原生音频传输接口；控制能力仍由 Windows 本机设置限制。
- 重连：控制通道中断会结束当前会话。Android 界面可使用重试流程建立一条全新的安全连接和媒体会话。
- 网络：Windows 若在 Osmium 启动时没有可用 LAN 网卡，会在系统网络地址变化后重新尝试启动配对监听。切换网卡/更换 IP 后，建议重启 Osmium 以刷新监听地址。
- 防火墙：附带 `scripts/Enable-Osmium-LAN-Firewall.ps1`，管理员运行后创建仅限 Windows Private 配置文件和 LocalSubnet 的 TCP 47992 与程序 UDP 入站规则。

## 本轮已执行的自动检查

以下检查在源码目录执行并通过：

```text
python3 scripts/verify-lan-only.py
python3 scripts/verify-lan-phase4.py
python3 scripts/test-lan-crypto-vectors.py
```

检查覆盖：

- Windows / Dart P-256、HKDF、HMAC、AES-GCM 关键代码路径；
- 固定 HKDF、会话密钥、方向密钥、媒体认证标签和握手证明向量；
- AES-GCM 正常解密及篡改标签/AAD拒绝；
- 控制帧单调序号规则；
- Windows / Android 原生 UDP AEAD 解密后再执行防重放序号记录；
- Windows 主机生成媒体 token，Android 请求不携带 token；
- LAN-only 启动门禁、Android API 24、三个 ABI 独立构建工作流；
- Mac 目录 SHA-256 与官方基线一致。

这些是源码静态检查和协议参考向量，不等价于 Windows / Android 真机互通测试。

## 尚未完成或没有实际验证的事项

1. 当前开发环境没有安装 .NET SDK、Flutter SDK 和 Dart SDK，因此没有在本环境编译 Windows EXE、Android APK，也没有执行 `flutter analyze` 或 Windows 编译器检查。GitHub Actions 的构建/分析工作流会在推送后运行，但本次没有实际运行远端 Action。
2. 没有两台实体设备可供网络联测，因此没有声称完成真实配对、鼠标键盘注入、视频帧到达、音频播放、断网恢复或多网卡环境测试。
3. Android 7.0/7.1 缺少 AAudio；当前音频后端没有 OpenSL ES 后备实现，Android 7.x 音频不保证可用。Android 8.0+ 才有 AAudio 路径，但仍需真机验证。
4. LAN 会话暂未挂接 AuxData 回调，剪贴板、文件传输等辅助功能暂不承诺可用。
5. 目前单台 Windows 主机同一时间只允许一个 LAN 控制会话。
6. 断线重连使用 UI 重试，需要重新协商密钥；不是自动无缝恢复。
7. 主机若在启动后切换到新的 Wi-Fi/网卡地址，建议重启 Osmium，使 TCP 配对监听绑定最新 LAN 地址。
8. 现有云账号/信令实现仍作为历史源代码保留在仓库中；LAN-only 发行模式在活跃启动和网络调用入口中将其关闭/阻断，并非把全部旧实现从仓库物理删除。

## 推荐真机验收顺序

1. 在 Windows 11 上安装 GitHub Actions 生成的完整版本，连接 Wi-Fi 或有线网络，并将 Windows 网络配置文件设为“专用”。
2. 在 Windows Osmium 设置中确认“允许远程控制”和“允许输入控制”；需要声音时开启主机音频采集。
3. 管理员打开 PowerShell，在源码 `scripts` 目录运行：
   `powershell -ExecutionPolicy Bypass -File .\Enable-Osmium-LAN-Firewall.ps1`
4. Windows 设置页生成配对二维码；Android Osmium 扫描。确认 Windows 弹窗中设备名称、设备 ID 和来源 IP 后点击“允许配对”。
5. Android 在附近设备中点击已配对电脑的“连接”。Windows 日志应显示 LAN IPv4 直连，路由值应为 `1`（`LanIPv4`），不能回落到 relay/STUN。
6. 先验证画面，再逐项验证鼠标移动、单击/双击、键盘输入、只读模式；最后验证声音。Android 7.x 跳过音频验收。
7. 保持 Wi-Fi 局域网连接，但在路由器侧断开 WAN，或在测试网络中断开互联网，确认发现/配对设备重连/新会话仍工作；不要关闭 Wi-Fi 本身。
8. 会话中断后用 Android 重试，确认重新建立会话；再到 Windows 设置撤销该手机，确认手机不能再连接，重新配对后恢复。
9. 如果不能发现或直连，先检查是否同一子网、路由器 AP/客户端隔离是否关闭、Windows 是否专用网络、防火墙是否已允许、VPN/虚拟网卡是否影响路由。

## 发布判断

Phase 4 是“已接通核心源码路径的集成预览版”，不是已经通过真机验收的稳定成品。完成 GitHub 构建并通过以上 Windows + Android 真机步骤后，才能把对应构建物标为可用发布版。
