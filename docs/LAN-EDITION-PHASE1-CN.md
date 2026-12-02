# Osmium LAN Edition：第一阶段（局域网设备发现）

本阶段基于原版 Osmium 源码进行增量改造，保留原版 Windows / Android UI 与现有串流引擎。

## 已实现

- Windows（C#）与 Android（Flutter / Dart）使用相同的 UDP IPv4 广播发现协议。
- UDP 端口：`47991`。
- 协议标识：`osmium-lan`；当前协议版本：`1`。
- 每 2 秒广播一次设备公告；10 秒未收到公告的设备会从列表移除。
- 公告包含设备 ID、设备名称、平台和角色；不包含账户令牌、访问密码、设备密钥或会话密钥。
- Windows 与 Android 的连接页展示发现到的设备及其局域网 IPv4 地址。
- Windows 和 Android 的 GitHub Actions 工作流均已增加 `push`、`pull_request` 触发方式；仍保留 `workflow_dispatch` 手动触发。
- Android 未配置永久签名密钥时仍可生成测试 APK；配置永久密钥后则使用正式签名配置。

## 非本阶段交付内容

**本阶段只实现设备发现，不代表 Osmium 已经具备纯离线远程串流能力。**

尚未实现：

1. LAN 设备配对码 / 二维码与双方确认流程。
2. 设备长期配对密钥的安全存储、密钥轮换与撤销。
3. 不经过云端信令的本地会话协调与连接请求协议。
4. 原生 `LanIPv4` 传输在不依赖 STUN 时的完整候选交换和直连入口。
5. 会话密钥协商、防重放和远程输入授权。
6. LAN-only 模式对账户 API、云端信令、STUN、TURN 和 relay 的彻底隔离。

当前原版 P2P 会话建立仍然由 Signaling / P2PCoordinator 流程驱动。因此，当前版本即使能在连接页发现设备，也不能据此认定断网状态下能建立远程会话。

## 局域网发现协议字段

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `protocol` | string | 固定为 `osmium-lan` |
| `version` | integer | 当前为 `1` |
| `type` | string | 固定为 `announce` |
| `deviceId` | string | 本机设备 ID（仅发现标识，不是认证凭据） |
| `deviceName` | string | 最长 64 字符 |
| `platform` | string | `windows` 或 `android` |
| `role` | string | `host`、`client` 或 `both` |
| `sentAtUtc` | integer | Unix 毫秒时间戳；接收端仍以本机接收时间计算 TTL |

发现数据包是未认证的广播信息。任何同一局域网设备都可能伪造公告；调用方必须在后续配对和会话握手中重新验证身份，不能直接信任设备 ID 或 IP 地址。

## 本地验证建议

1. 在同一 Wi-Fi 或同一有线子网中分别运行 Windows 和 Android 版本。
2. 打开两个设备的“连接”页面。
3. 应在 2–6 秒左右看到对端名称、平台和局域网 IPv4 地址；具体时间受 Wi-Fi 省电、广播转发和系统调度影响。
4. 关闭其中一端或切断其网络，列表应在约 10 秒 TTL 后移除该设备。
5. 将两台设备放到不同 VLAN、访客 Wi-Fi 或启用 AP/client isolation 的网络中，发现可能失败；当前实现不会回退到云端来冒充本地发现成功。

Windows 防火墙或第三方安全软件可能阻止入站 UDP `47991`。请只在可信的家庭 / 私有网络中允许该应用进行局域网通信，不建议对公共网络开放。

## Android APK 与 Windows EXE 构建

仓库现有的两个工作流已改为在代码 `push` 和 `pull_request` 时运行：

- `.github/workflows/Build Mobile.yml`：分析 Flutter 项目并构建 Android APK（`arm64-v8a` + `x86_64`）。
- `.github/workflows/Build and Package.yml`：构建 Windows 原生引擎、Windows 应用安装程序 EXE 和便携 ZIP。

构建完成后，在 GitHub 仓库的 **Actions → 对应工作流运行记录 → Artifacts** 下载产物。

### Android 签名

若没有设置以下仓库 Secrets，工作流会使用 GitHub runner 的临时 Android debug keystore 构建测试 APK：

- `ANDROID_KEYSTORE_BASE64`
- `ANDROID_KEYSTORE_PASSWORD`

此测试 APK 用于安装验证，不适合跨多次 CI 构建覆盖更新，因为不同 runner 可能生成不同 debug key。

要制作可持续升级的 APK，应在自己的电脑生成并妥善备份长期 keystore，再将其 Base64 内容和密码写入上述 GitHub Secrets。不要把 keystore、密码或 `key.properties` 提交到仓库。

### Windows EXE

现有 Windows 工作流会生成安装程序 EXE 和便携 ZIP。未配置代码签名证书时，Windows SmartScreen 可能显示未知发布者提示；这不等于程序一定有恶意，但用户应只从自己的可信构建记录下载。

## 本次构建验证状态

源码包生成环境没有安装 .NET SDK、Flutter SDK 或 Dart SDK，因此没有在本地完成 Windows / Android 编译。请以 GitHub Actions 实际执行结果为准；如构建失败，需要根据对应 job 的日志继续修正，不能把当前源码包描述为已经编译通过。
