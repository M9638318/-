# Phase 3B 补丁应用说明

## 应用范围

`Osmium-LAN-Edition-phase3B.patch` 是**相对于 Osmium-LAN-Edition Phase 3A 源码**的增量补丁，不是相对于最初的 Osmium-master 原版源码。若当前 Git 仓库还没有 Phase 3A，请直接使用随包提供的完整源码 ZIP，或先应用 Phase 1、2、3A。

## Git Bash / Windows Terminal

在 Phase 3A 仓库根目录运行：

```bash
git status --short
git switch -c feature/osmium-lan-phase3b
git apply --ignore-space-change --check Osmium-LAN-Edition-phase3B.patch
git apply --ignore-space-change Osmium-LAN-Edition-phase3B.patch
python scripts/verify-lan-only.py
git status --short
```

静态门禁全部 PASS 后再提交并推送：

```bash
git add -A
git commit -m "Add Osmium LAN Edition Phase 3B offline isolation"
git push -u origin feature/osmium-lan-phase3b
```

推送后，Android 和 Windows 工作流会自动触发。请以 GitHub Actions 的真实构建结果为准；本地静态脚本通过不代表 APK / EXE 已经编译成功。

## 完整源码 ZIP

完整源码压缩包已包含 Phase 1、2、3A 和 3B 的全部文件。解压后将 `Osmium-master` 目录内容放进新的 GitHub 仓库即可。不要把压缩包外层目录再套一层重复的 `Osmium-master/Osmium-master`。

## 当前功能状态

本阶段关闭了账号云请求、云信令、在线更新和旧远程会话入口，但本地安全配对 / 会话 broker 尚未实现。当前版本只能在局域网发现设备，不能远程控制；这是刻意的安全失败关闭策略。
