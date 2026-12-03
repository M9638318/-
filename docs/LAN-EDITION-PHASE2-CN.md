# Osmium LAN Edition 第二阶段说明

版本：1.1.3+7

## 本阶段交付

1. Windows 原生引擎新增 `Osmium_CreateLanTransport`，并由 `EngineService.TryCreateLanTransport()` / `DestroyLanTransport()` 提供托管调用入口。
2. Android 原生引擎新增 `OsmiumMobile_CreateLanTransport`，并通过 Dart FFI 暴露 `OsmiumEngine.createLanTransport()`。
3. 两端的 LAN transport 都会绑定本机 UDP Socket、枚举本地网络接口并生成本地候选；该入口显式关闭 STUN 探测，不访问 STUN 主机名、不做外部 DNS 查询。
4. Android AAudio 改为运行时 `dlopen`/`dlsym`，不再在动态库装载时强制依赖 `libaaudio.so`。
5. Android 最低 SDK 调整为 API 24（Android 7.0），GitHub Actions 增加 `armeabi-v7a`、`arm64-v8a`、`x86_64` 三种 ABI 的编译与产物检查。
6. Windows / Android 版本号提升到 1.1.3+7 / 1.1.3。

## Android 兼容范围

- `minSdk = 24`：目标最低安装版本是 Android 7.0。Android 7.1（API 25）同样在最低版本范围内。
- Android 6.0（API 23）及更低版本：当前采用的 Flutter 工具链不再支持这些系统作为受支持部署目标，因此本版本不承诺安装或运行。不要仅手动把 `minSdk` 改成 23；Flutter 引擎和插件可能仍然不兼容。
- APK 会包含 `armeabi-v7a`（32 位 ARM）、`arm64-v8a`（64 位 ARM）和 `x86_64`（64 位 x86）原生库。是否能在具体旧设备上安装，还取决于 CPU ABI、系统厂商实现、可用内存和硬件解码能力。
- AAudio 从 Android API 26 才提供。Android 7.x（API 24/25）下，本阶段会跳过 AAudio 音频播放与麦克风采集，保证缺少 `libaaudio.so` 时不会因为原生库硬链接而导致应用启动失败；本阶段还没有加入 OpenSL ES/Oboe 的旧版音频回退。Android 8.0（API 26）及以上仍使用 AAudio。

## STUN-free LAN transport 的边界

`createLanTransport()` 仅负责创建本地 UDP 传输对象并返回本机候选列表。它不会：

- 认证广播发现的设备身份；
- 与另一台设备交换会话密钥；
- 完成配对码确认或设备信任保存；
- 自动调用 `ConnectPeerP2P`；
- 绕过当前会话控制层里的云信令 / 账号流程。

所以第二阶段是“本地直连传输底座”，不是已经完成的完全离线远程控制版本。第一阶段 UDP 广播仍只是未认证设备发现。不要把收到的设备广播当作授权。

## 构建方式

GitHub Actions 的 `Build Mobile` 会在 push / pull request 时：

1. 获取 Flutter 3.47.9 与 Android SDK / NDK；
2. 执行 `flutter analyze`；
3. 编译 API 24 起步、三 ABI 的 Release APK；
4. 检查 APK 中包含三种 ABI 的 `libosmium_mobile_engine.so`；
5. 上传 APK Artifact。

`Build and Package` 负责 Windows 构建和安装包。首次 GitHub Actions 构建仍必须以日志为准；本开发环境没有完整 .NET / Flutter / Android SDK，不能在此宣称已通过真实编译。

## 建议旧设备验证矩阵

| 测试设备 | 重点检查 |
|---|---|
| Android 7.0 / 7.1，32 位 ARM | APK 安装、应用启动、局域网发现、视频/输入链路；音频本阶段不支持 |
| Android 7.0 / 7.1，64 位 ARM | 同上，确认对应 ABI 载入 |
| Android 8.0+ | 确认 AAudio 播放和麦克风正常 |
| Android 6.0 及以下 | 不列入本版本支持范围 |

局域网发现是否成功还会受路由器 AP/client isolation、Windows 防火墙、VPN、多网卡以及 Android 厂商省电策略影响。
