# Osmium LAN Edition Phase 4 补丁应用说明

本补丁以 **Osmium LAN Edition Phase 3B** 为唯一基线，不适用于未经 Phase 3B 修改的原版 Osmium。

## 方式一：使用完整源码包（推荐）

1. 先备份你自己的 GitHub 仓库目录。
2. 下载 `Osmium-LAN-Edition-phase4.zip` 并解压。
3. 将解压后 `Osmium-master` 目录内的文件复制到你的仓库根目录，覆盖同名文件；不要覆盖或删除仓库根目录的 `.git` 文件夹。
4. 使用 Git 查看变更，确认无误后提交并推送。

## 方式二：用 Git 补丁更新 Phase 3B

在 **Phase 3B 仓库根目录**打开 PowerShell（此处应能看到 `.github`、`src`、`mobile`、`native` 等目录）：

```powershell
git switch -c osmium-lan-phase4
git apply --check "D:\Downloads\Osmium-LAN-Edition-phase4.patch"
git apply "D:\Downloads\Osmium-LAN-Edition-phase4.patch"
git status --short
```

确认变更后：

```powershell
git add -A
git commit -m "Build Osmium LAN Edition Phase 4"
git push -u origin osmium-lan-phase4
```

如果 `git apply --check` 报错，请停止，不要强制应用；确认当前仓库确实是 Phase 3B，并且没有未提交的同文件修改。

## GitHub Actions 构建

推送后，在 GitHub 仓库的 Actions 页面查看构建结果。Android 工作流按 `armeabi-v7a`、`arm64-v8a`、`x86_64` 分别生成 APK；Windows 工作流构建完整版本和轻量包。此源码包在当前环境中尚未用 .NET / Flutter SDK 实际编译，GitHub Actions 结果才是下一步构建验收依据。

## 首次真机部署注意事项

- Windows 网络配置文件应为“专用”；必要时以管理员身份运行 `scripts\Enable-Osmium-LAN-Firewall.ps1`。
- Windows 设置中开启“允许远程控制”和“允许输入控制”。
- 首次连接必须扫描 Windows 设置页生成的 3 分钟有效二维码，并在 Windows 弹窗中手动批准。
- 两台设备需在同一可互通的局域网；路由器不能启用客户端隔离。
- LAN 模式不会回退到 STUN、TURN 或云中继。
- Windows 切换网络或更换 IP 后，建议重启 Osmium 刷新配对监听地址。

详细协议和未验证项目见 `docs/PHASE4-LAN-PROTOCOL-CN.md`、`docs/PHASE4-STATUS-AND-TESTS-CN.md`。
