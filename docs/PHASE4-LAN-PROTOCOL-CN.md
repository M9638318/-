# Osmium LAN Edition · Phase 4 本地安全协议

## 1. 范围

Phase 4 将 Phase 3B 的“断开云端入口”推进到 Windows 与 Android 之间的本地安全会话路径。网络地址必须为私有或链路本地 IPv4；不调用 DNS、STUN、TURN、云信令或云中继。设备发现 UDP 47991 仅用于显示附近设备，发现广播不构成身份认证，也不授权远程控制。

## 2. 首次配对

1. Windows 端监听 TCP 47992，只绑定筛选后的私有/链路本地 IPv4 网卡。
2. 用户在 Windows 设置页创建一次性邀请。邀请格式为 `OSMIUM-LAN1:` 加 Base64URL JSON，含主机设备 ID、IP、端口、过期时间和 32 字节随机配对秘密；默认 3 分钟有效。
3. Android 扫描邀请后，与 Windows 建立 TCP 连接。双方交换 P-256 临时 ECDH 公钥和 32 字节随机 nonce。
4. 双方通过 HKDF-SHA256 派生握手认证密钥，并对完整握手 transcript 做 HMAC-SHA256 双向证明。Windows 端弹窗显示设备 ID、设备名及来源 IP，用户必须手动批准。
5. 配对密钥通过 HKDF-SHA256 从 ECDH 共享秘密、一次性邀请秘密和双方 nonce 派生。Windows 使用当前 Windows 用户 DPAPI 保护后保存；Android 使用 `flutter_secure_storage` 保存。
6. 旧邀请在成功配对后立即消费；配对失败时仍受短时有效期和单次并发预留保护。已配对设备可在 Windows 设置页撤销。

配对秘密不会直接成为媒体密钥。重新连接时双方仍会重新生成 P-256 临时密钥并交换新 nonce，以已保存的配对密钥认证双方并派生全新的会话密钥。

## 3. TCP 控制通道

- 使用 HKDF-SHA256 从每次握手的会话材料派生 `osmium-lan-c2h` 和 `osmium-lan-h2c` 两把方向密钥。
- 每个 JSON 帧使用 AES-256-GCM。帧结构为 4 字节大端长度，随后为 8 字节大端序号、密文和 16 字节 GCM 标签。
- Nonce 为 4 字节方向前缀（`C2H1` / `H2C1`）加 8 字节序号；AAD 包含同一方向前缀和序号。
- 接收端只接受严格等于下一期望值的序号，重复、跳号、乱序或认证标签错误的帧会被拒绝。
- 心跳间隔 5 秒，主机 20 秒无控制帧即结束会话；重连必须重新进行密钥协商，不沿用旧会话密钥。

## 4. 原生 UDP 媒体会话

1. Android 在已认证 TCP 控制通道内提交自己的 LAN IPv4 候选地址。
2. Windows 主机生成 16 字节随机媒体 token，并在加密控制通道中返回 token、视频/音频候选和媒体认证标签；Android 不得指定媒体 token。
3. 双方分别调用现有原生 `CreateLanTransport` / `ConnectPeerP2P`，只允许 `lan4` 候选，且最终路由必须为 `TransportRoute::LanIPv4`。
4. P2P 打洞 bootstrap 完成后，双方再启用原生 AES-GCM 传输加密并关闭 KCP。媒体鉴权使用会话密钥派生的 HMAC 标签。
5. 视频使用原生屏幕采集、编码、解码和 Surface 渲染链；输入事件沿原生既有控制链传回 Windows。Windows 仍受“允许远程控制”和“允许输入控制”设置约束；只读会话不会开放输入。
6. 音频使用独立 token（媒体 token 的派生变体）和由会话密钥 HMAC 派生的独立音频 AES 密钥。主机只有在音频 UDP 直连成功时才附加音频传输。
7. Windows 与 Android 原生 UDP 接收端在完成 AEAD 解密后才记录接收序号，拒绝重复/过旧包。

## 5. 当前不包含的功能

- LAN 会话未启用辅助数据通道回调，因此剪贴板、文件传输等依赖 AuxData 的功能不保证可用。
- 断线后需要用户触发重试；重试会重新做配对密钥认证、临时 ECDH 和媒体 token 协商，不是无感无缝切换。
- 当前只走同一局域网内的 IPv4 直连；不支持跨 VLAN 路由、IPv6、STUN/TURN、云中继或互联网远控。
- Android 7.0/7.1（API 24/25）可以保留视频/输入核心路径，但系统没有 AAudio；当前音频后端没有 OpenSL ES 兼容实现，不能承诺 Android 7.x 音频。Android 8.0（API 26）及以上才具备 AAudio 路径，仍需在具体设备验证。

## 6. 重要安全边界

- UDP 发现包可伪造；只有完成配对密钥认证的 TCP 握手才会进入会话。
- 任何设备首次配对都必须在 Windows 本机确认。不要把未信任来源的二维码交给他人。
- Windows 的配对监听和防火墙规则限定在私有网络。不要将 TCP 47992 或动态 UDP 端口转发到公网。
- 撤销设备只在 Windows 主机本机删除该设备的配对密钥；需要再次连接时必须重新扫描新邀请并再次确认。
