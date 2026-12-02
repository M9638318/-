# 上传 GitHub 并自动构建 APK / EXE（中文）

1. 下载本次提供的源码 ZIP，并在电脑上解压。
2. 打开解压后的 `Osmium-master` 文件夹，确认里面直接能看到 `Osmium.sln`、`mobile`、`src`、`native`、`.github` 等项目内容。
3. 将这些内容放到你自己的 GitHub 仓库根目录。不要只上传 ZIP 文件，也不要把 `.github/workflows` 文件夹漏掉。
4. 提交并推送代码后，打开仓库的 **Actions** 页面。`Build Mobile` 和 `Build and Package` 会自动开始。
5. 等两个工作流都结束后，分别打开成功的运行记录，在页面底部的 **Artifacts** 下载 Android APK、Windows 安装程序和便携 ZIP。

## 重要说明

- 第一次可以不配置 Android 签名 Secrets，工作流会生成仅供测试的 debug-key 签名 APK。
- 要让后续版本能覆盖更新前一版 APK，必须使用同一份永久 keystore，并配置仓库 Secrets：`ANDROID_KEYSTORE_BASE64`、`ANDROID_KEYSTORE_PASSWORD`。
- Windows EXE 当前未自动进行商业代码签名，Windows 可能显示未知发布者提示。
- 这版已经加入局域网设备自动发现，但尚未完成离线配对和不依赖云端的远程会话建立；不要把当前 APK / EXE 当作已经完成的纯离线串流版。
