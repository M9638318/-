# Osmium LAN Edition — Phase 3A（安装包瘦身与 ABI 拆分）

版本：Windows 1.2.0 / Android 1.2.0+8。Mac 工程与构建流程保持不变。

## 本阶段已完成的源码改动

1. Android 从一个包含 `armeabi-v7a`、`arm64-v8a`、`x86_64` 三种 ABI 的 Fat APK，改为分别构建三个独立 APK。每个 APK 只携带对应 ABI 的 `libosmium_mobile_engine.so`。
2. Android 的 MiSans 字体由四个完整字重（约 31 MB）改为一个按当前应用源码字符子集化的 Regular 字体（约 236 KB）。500/600/700 字重由 Flutter 字体匹配机制合成；动态内容中不在子集内的字符交由系统回退字体显示。
3. Windows 中文字体从约 11.5 MB 的完整字体替换为基于当前源码字符子集化的版本（约 244 KB）。通过 MSBuild `Link` 保持运行时文件名 `/Assets/zh-cn-l.ttf`，原 XAML 字体引用无需更改。
4. Android GitHub Actions 在一次运行中分别构建 ARMv7、ARM64、x86_64 APK，检查每个包只含对应 ABI 的引擎，并检查原生引擎不硬链接 Android 8 才提供的 `libaaudio.so`。
5. Android 版本号提升到 `1.2.0+8`，Windows 提升到 `1.2.0`。

## 本阶段没有完成的事项（重要）

**这不是最终纯局域网版本。** 原版账号和云端会话架构仍然存在，登录页面、AccountService、SignalingClient、P2PCoordinator 以及部分云端功能尚未从 Windows / Android 完整移除。不能把本阶段的 APK/EXE 宣称为“无需账号、断网即可远程串流”。

原因是原版会话建立深度依赖账号与信令状态。仅删除登录页或停止启动信令，会使原有连接入口失效，并不会自动产生可用的 LAN 会话。完整 LAN-only 改造必须先实现本地配对、双向认证/密钥协商、本地会话协调、原生媒体通道对接和授权控制，再整体移除账号服务；这些不应以隐藏 UI 的方式伪装完成。

## Android 版本兼容说明

- `minSdk=24`：Android 7.0 / 7.1 起步。
- ARMv7、ARM64、x86_64 分别提供独立 APK。
- Android 6.0（API 23）及以下不在本阶段支持范围内。
- ARMv7 设备必须下载 `armeabi-v7a` APK；ARM64 设备优先下载 `arm64-v8a` APK。x86_64 仅供相应设备/模拟器。

## 字体子集说明

子集依据当前仓库中的 Dart、C#、XAML、XML、JSON、YAML、Markdown 等文本抽取字符，再加入常用 ASCII、拉丁扩展、标点及全角字符。动态设备名称、用户输入、远程桌面文字等内容可能出现子集之外的汉字；此类字符会使用 Android/Windows 系统字体回退。若测试发现常见界面字符缺字，应把该字符加入 `scripts/font-subset-extra.txt` 后重新生成字体。

原始字体来自本仓库已有资源；本阶段保留字体名称和家族标识，不改变 Mac 的字体资源。

## 本地验证状态

已执行：
- 检查字体子集表及字体 family 名称；
- 检查旧字体资源引用已从 Android pubspec / Windows csproj 移除；
- 检查 Windows XAML 原字体 URI 通过 MSBuild Link 保持兼容；
- 检查工作流中三个 ABI 的独立构建与产物校验逻辑；
- 检查版本号与 Android versionCode。

当前环境未安装 Flutter / Dart / .NET SDK，因此未在此处执行真实 APK/EXE 编译。GitHub Actions 首次构建结果仍是最终依据。

## Windows 两种发布包

GitHub Actions 现在保留原有自包含安装程序和便携 ZIP，并新增 `Osmium-Lightweight-*.zip`：

- 完整安装版/原便携版：保留自包含部署，下载体积较大，但不要求用户预先安装 .NET / Windows App Runtime。
- Lightweight：使用 framework-dependent 发布，不携带 .NET 运行时和 Windows App Runtime；用户需自行安装匹配的 .NET 8 Runtime (x64) 与 Windows App Runtime。原生引擎、FFmpeg、SDL 和驱动仍必须随包提供，因此它不会缩小到只有 EXE 几 MB。

轻量包的最终大小与能否正常启动必须以 GitHub Actions 构建和 Windows 实机测试为准。本环境没有 Windows/.NET SDK，未在此处执行发布测试。
