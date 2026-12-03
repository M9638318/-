# Osmium LAN Edition · QR 配对与局域网发现故障排查

## 这次修复了什么

Phase 4 在 Windows 多网卡电脑上只把一个 IPv4 地址写进二维码。若该地址属于 Hyper-V、虚拟交换机、另一块网卡或 VPN 侧网络，手机就会连接错误的目标地址。修复版把所有实际成功监听 TCP 47992 的私有 IPv4 地址写进邀请，Android 依次尝试这些地址。

Android 发现此前只发送 `255.255.255.255`，现在还会通过 Android 原生网络接口枚举取得每张可用网卡自己的定向广播地址，并在每轮发现时刷新列表。

Windows 设置页新增监听地址状态和“允许局域网连接（管理员）”按钮。该按钮会通过 UAC 启动随程序发布的防火墙脚本。防火墙规则只应用于 Private/Domain 配置文件并限制 RemoteAddress 为 LocalSubnet，不会给 Public 网络开放端口。

Windows 网络地址变化后，LAN pairing listener 会重新绑定当前可用的私有 IPv4 地址。

## 先在 Windows 做这几个检查

1. 确认 Windows 和 Android 连接到同一个家庭/办公 Wi-Fi 或同一子网；不要让手机连访客 Wi-Fi。
2. Windows 设置 → 网络和 Internet → Wi-Fi/以太网 → 当前网络属性，将可信网络配置文件设为“专用（Private）”。
3. 打开 Osmium LAN Edition → 设置 → 局域网设备配对。确认页面显示“配对服务正在监听 TCP 47992”，并且列出了电脑的局域网地址。
4. 点击“允许局域网连接（管理员）”，在 UAC 对话框允许，在 PowerShell 窗口确认 TCP 47992 与 UDP 本地网段规则已创建。
5. 重新生成二维码再扫描。二维码有效期为 3 分钟；每次重新生成都会废弃上一个未使用邀请。
6. 扫描后留意 Windows 是否弹出“新的局域网设备配对请求”。出现弹窗意味着手机已通过网络到达配对监听器；之后若失败，应检查认证日志，而不是再排查 Wi-Fi 发现广播。

## 使用诊断脚本

在 Windows 源码包 `scripts` 目录运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\Test-Osmium-LAN.ps1
```

重点看：

- `TCP 47992 listener` 必须显示监听端点。
- `UDP 47991 discovery listener` 应显示发现端点。
- NetworkCategory 应为 Private（或 Domain）。
- `Osmium LAN firewall rules` 应看到两条 Enabled 规则。

## 根据手机提示判断问题

| 现象 | 优先检查 |
|---|---|
| 连接超时 | 二维码地址不在当前子网、AP/客户端隔离、手机和电脑不在同一局域网 |
| Connection refused | Windows Osmium 未运行、配对 broker 未监听、TCP 47992 被其他程序占用 |
| Windows 没有出现配对批准弹窗 | TCP 连接尚未到达握手批准阶段，先看监听、防火墙、地址 |
| Windows 已弹出批准，手机随后报告认证错误 | 双端版本不匹配、邀请过期、邀请重新生成或握手数据异常 |
| 能配对但设备列表仍不显示 | UDP 47991 广播被路由器隔离；二维码配对和 UDP 发现是两套独立机制 |

## 限制

此修复增强地址选择、广播发现和 Windows 防火墙配置，不会绕过路由器 AP/客户端隔离，也不会把跨 VLAN/VPN 连接伪装为同一局域网。若两个设备不在同一可互通子网，纯 LAN 模式不会尝试公网 STUN/TURN 或中继。
