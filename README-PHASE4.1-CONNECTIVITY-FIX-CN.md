# Osmium LAN Edition · Phase 4.1 Connectivity Repair

本版本针对 Phase 4 的“Windows 与 Android 无法互相发现、扫码后 TCP 配对失败”进行连接层修复。

## 主要改动

1. Windows 二维码邀请包含配对 broker 实际监听的全部私有 IPv4 地址，不再只选择单个网卡地址。
2. Android 扫描后按顺序尝试所有候选地址，并在全部失败时显示端口、防火墙、子网和 AP 隔离检查提示。
3. Android 通过原生 `NetworkInterface` 获取每张网卡的 IPv4 定向广播地址；发现服务同时发送定向广播与全局广播，并定期刷新接口信息。
4. Windows 在 DHCP、Wi-Fi 漫游或网卡地址变化后重新绑定 TCP 47992 监听器。
5. Windows 设置页显示当前监听地址、提供 UAC 防火墙授权按钮；防火墙规则限制为 Private 配置文件和 LocalSubnet。
6. 增加 `Test-Osmium-LAN.ps1` 诊断脚本以及 `verify-lan-connectivity-fix.py` 静态回归门禁，GitHub Actions Windows/Android 工作流都会运行该门禁。

## 构建与升级

推荐使用完整源码 ZIP 更新仓库。若在已有 Phase 4 Git 仓库上升级，可应用 `Osmium-LAN-Edition-phase4.1-connectivity-fix.patch`。

```bash
git apply --check Osmium-LAN-Edition-phase4.1-connectivity-fix.patch
git apply Osmium-LAN-Edition-phase4.1-connectivity-fix.patch
```

Android 重新构建三个 ABI APK；Windows 重新构建完整版本和轻量版本。安装后先运行 Windows Osmium，在设置页点击“允许局域网连接（管理员）”，然后重新生成二维码。

## 适用条件

设备必须连接到同一可互通的局域网。路由器若启用了访客网络隔离、AP isolation 或客户端隔离，纯 LAN 连接仍会失败。本修复不会启用 STUN/TURN、公网或云中继。

## 验证边界

静态门禁、协议向量、工程 XML/YAML 检查通过；Android 定向广播 Kotlin 逻辑已用本机 Kotlin/JVM 编译检查。当前环境未安装 .NET SDK、Flutter SDK、Dart SDK，也没有用户的 Windows/Android 实体网络，因此没有声称真实 APK/EXE 编译或真机互通通过。

## Phase 4.1 Diagnostic 增补

Android 扫码流程增加内存诊断记录：扫码回调、二维码前缀识别、扫码页返回、空结果分支、候选 IP 连接/握手失败与成功状态。失败时显示可复制诊断窗口。诊断不记录二维码原文、邀请密钥、配对密钥或设备 ID。此增补用于定位“扫码后返回配对页但没有提示”的问题。
