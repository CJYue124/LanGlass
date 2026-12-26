# 局域网投屏 · LanGlass

在手机浏览器里实时查看 Windows 桌面。电脑打开程序，手机扫码，电脑点一下「允许查看」就能连接。手机无需安装 App，电脑和手机之间直接传输画面，无需账号或外部服务器。

**v0.1.0 只提供观看功能。** 手机可以放大和平移画面，不会改变电脑的分辨率，也不能操作电脑或收发文件。

## 下载与安装

适用于 Windows 10 / 11 x64，需 .NET Framework 4.8 或更高版本。两种安装方式任选其一。

| 版本 | 使用方法 |
| --- | --- |
| [便携版 ZIP](https://github.com/CJYue124/LanGlass/releases/download/v0.1.0/LanGlass-0.1.0-Portable.zip) | 解压至固定文件夹，双击 `LanGlass.exe` |
| [安装版 MSI](https://github.com/CJYue124/LanGlass/releases/download/v0.1.0/LanGlass-0.1.0-Setup.msi) | 双击安装，从开始菜单打开「局域网投屏」。关闭程序后可从 Windows「已安装的应用」卸载 |

当前程序未签名。[下载文件校验值](https://github.com/CJYue124/LanGlass/releases/download/v0.1.0/SHA256SUMS.txt) 可用于核对文件完整性。手机页面随程序分发，不必另外搭建网站。

## 怎么用

1. **电脑打开程序。** 确认电脑和手机连到同一个可以互相访问的局域网。有多张网卡时，可点窗口左下角的网卡名称切换。
2. **手机扫码。** 在浏览器中打开扫码结果。也可以在地址栏输入电脑上显示的整个地址，包括 `http://` 和端口，然后填写 6 位配对码。
3. **电脑确认。** 确认刚刚是自己发起的请求，核对来源 IP 后点「允许查看」。确认前不会发送桌面画面。看到陌生请求请点「拒绝」。
4. **手机查看。** 默认按比例显示整张桌面。双指捏合或展开可缩放，放大后同向滑动可平移。横竖屏均可使用。轻触画面唤出工具栏，点「适应屏幕」可恢复全景。
5. **结束。** 在手机点「断开」，或在电脑点「结束共享」。关闭程序也会停止共享。下次连接需要重新配对并获得电脑端许可。

> **请只在可信局域网中使用。** 本版采用 HTTP 和 WebSocket，配对与画面传输未加密。共享范围包含所有显示器，请先关闭敏感窗口和通知。不要转发二维码，也不要将端口映射到公网。

## 常见问题

**为什么 Windows 又询问网络权限？** 手机需要主动连接电脑。Windows 防火墙的应用规则会匹配可执行文件路径，换目录或改用安装版时可能再次询问。固定使用同一份程序，仅在可信网络中允许连接，保留防火墙开启状态。

**手机打不开页面？** 请核对网卡、地址和端口。本版只接受所选局域网 IPv4 地址所在子网的连接，默认端口为 47321，占用时会尝试到 47330。访客 Wi-Fi 和部分校园网络会隔离不同终端。

**配对码失效了？** 空闲时每 5 分钟换码，连接请求保留 45 秒。拒绝或结束后请用新码重连。一次只能有一台设备观看。

**画面能有多清楚？** 桌面按比例缩放到 1920 × 1080 以内，以 JPEG 帧传输。帧率和延迟受电脑性能、桌面内容和 Wi-Fi 质量影响。当前已在 Windows 上用 Chrome 移动视口验证真实桌面传输，Android 和 iPhone Safari 真机仍待验证。

## 从源码构建

在项目根目录用 Windows PowerShell 运行下面的命令。仅生成便携版可在末尾加 `-PortableOnly`。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

脚本使用系统自带的 .NET Framework C# 编译器和 Windows Installer。首次构建会从 NuGet 下载 [QRCoder 1.10.0](https://www.nuget.org/packages/QRCoder/1.10.0)，校验 SHA-256 后缓存在 `.work`。程序和安装包输出到 `dist`。

## 参与开发

欢迎通过 [Issues](https://github.com/CJYue124/LanGlass/issues) 报告问题或认领下列任务。请注明 Windows 版本、浏览器和复现步骤，截图中请遮住地址、配对码和二维码。

- [ ] 在 Android Chrome 和 iPhone Safari 上验证扫码、双指平移、屏幕旋转和断网恢复，记录浏览器版本及异常情况。
- [ ] 验证多显示器中副屏在左侧或上方时的画面边界、缩放比例和指针位置。
- [ ] 改善高分辨率桌面的采集与编码速度，提交前后用同一台电脑、同一分辨率对比画面清晰度和帧率。

Windows 端代码在 [src](src)，手机页面在 [web](web)。提交修改前请阅读[测试说明](tests/README.md)。

## 许可证

Copyright © 2026 CJYue124。项目采用 [GNU GPL 第 3 版](LICENSE)（`GPL-3.0-only`）。[v0.1.0 源码](https://github.com/CJYue124/LanGlass/tree/v0.1.0) 包括构建与打包脚本。第三方组件 QRCoder 采用 MIT 许可，两份许可文本均随发行包提供。
