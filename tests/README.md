# 验证局域网投屏

先在 Windows 的项目根目录执行 [构建命令](../README.md#从源码构建)。下列步骤分别验证安装包、本机传输和手机端体验。

## 安装与卸载

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\installer.ps1
```

脚本将 MSI 安装到 `.work\installed`，对比安装后 EXE 和便携版的 SHA-256，检查开始菜单快捷方式，然后卸载并检查文件、快捷方式和安装登记。发现现有安装时会停止。默认不会启动应用。

## 本机传输

需要有可用的局域网网卡、Chrome 和带 Tk 的 Python 3。首次测试时安装依赖。

```powershell
python -m pip install --target .work/py playwright zxing-cpp Pillow psutil
python -X utf8 tests/desktop.py
python -X utf8 -u tests/smoke.py --brief chrome
```

桌面测试识别程序自身窗口中的二维码。传输测试会启动本机浏览器，向程序申请查看权限，并在确认请求来自本机后自动同意。**请在可信网络中测试，开始前关闭敏感内容。** 屏幕上会短暂出现计时色块，脚本在画布对应位置检查颜色变化。程序窗口的测试截图留在 `.work` 中，请勿上传。

省略 `--brief` 可额外验证双指手势、旋转、两端主动结束和无响应端超时。WebKit 的桌面版本只能辅助排查兼容性，不能替代 iPhone Safari 真机验证。

## 手机真机

- 用相机扫描二维码，先在电脑拒绝。检查手机始终看不到画面，旧二维码不能重新使用。
- 再次扫码并同意。移动一个窗口，确认手机画面持续更新。观察电脑上的指针是否稳定。
- 放大右下角，保持双指间距平移到左上角。旋转屏幕，点「适应屏幕」，检查是否居中、比例正确且边缘完整。
- 先后尝试在手机断开、电脑结束共享、关闭手机 Wi-Fi。每次重新连接都应使用新码并再次获得许可。

反馈时请注明设备和浏览器版本。避免公开包含局域网地址、二维码或私人桌面内容的截图。
