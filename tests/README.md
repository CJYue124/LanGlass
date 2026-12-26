# 验证局域网投屏

先在 Windows 的项目根目录执行 [构建命令](../docs/development.md)。下列步骤分别验证安装包、本机传输和手机端体验。

## 无界面回归

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\sessions.ps1
```

在回环地址测试拒绝、旧码失效、重复连接和 20 次主动或异常断开重连。文件测试覆盖取消、截断、覆盖确认以及含中文文件名和空文件的多文件队列，逐字节比对内容。使用生成的横竖屏图片验证 Android 投屏协议、仅观看和撤权。不会采集桌面或向操作系统发送鼠标键盘输入。

在包含视频模块的标准构建完成后，可使用 `tests\sessions.ps1 -Video` 额外检查 H.264 编解码。测试在 1920 × 1080、1080 × 1920、1728 × 1080 和 1280 × 720 下分别生成 36 帧图案，核对顺序、颜色、边界和请求关键帧的结果，不采集桌面。

## 安装与卸载

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\installer.ps1
```

脚本将 MSI 安装到 `.work\installed`，对比安装后 EXE 和便携版的 SHA-256，检查开始菜单快捷方式，然后卸载并检查文件、快捷方式和安装登记。发现现有安装时会停止。默认不会启动应用。

升级验证时，将正式发布的 `LanGlass-0.4.0-Setup.msi` 放入 `dist`，再加上 `-Upgrade`。另可用 `-Upgrade -From 0.1.0` 验证首版升级。用 `-Basic` 构建的 MSI 测试时也加 `-Basic`。脚本先验证旧包哈希，再安装旧版、升级到当前构建，并检查旧版的注册和快捷方式是否都已清理。

## 本机传输

需要有可用的局域网网卡、Chrome 和带 Tk 的 Python 3。首次测试时安装依赖。

```powershell
python -m pip install --target .work/py playwright zxing-cpp Pillow psutil
python -X utf8 tests/desktop.py
python -X utf8 -u tests/smoke.py --brief chrome
```

桌面测试识别程序自身窗口中的二维码。传输测试会启动本机浏览器，向程序申请查看权限，并在确认请求来自本机后自动同意。**请在可信网络中测试，开始前关闭敏感内容。** 屏幕上会短暂出现计时色块，脚本在画布对应位置检查颜色变化。程序窗口的测试截图留在 `.work` 中，请勿上传。

省略 `--brief` 可额外验证双指手势、旋转、两端主动结束和无响应端超时。默认使用已安装的 Chrome。可选的 WebKit 检查使用项目内的浏览器目录。

```powershell
$env:PYTHONPATH = (Resolve-Path .work/py).Path
$env:PLAYWRIGHT_BROWSERS_PATH = (Resolve-Path .work).Path + '\browsers'
python -m playwright install webkit
python -X utf8 -u tests/smoke.py webkit
```

Windows 上的 Playwright WebKit 27.2 在持续绘制和读取画布时曾出现几秒的停顿，可能超过单次色块检测的 2.5 秒时限。请保留超时记录，单独记录实际 iPhone Safari 的体验。

## 手机真机

- 用相机扫描二维码，先在电脑拒绝。检查手机始终看不到画面，旧二维码不能重新使用。
- 再次扫码并同意。移动一个窗口，确认手机画面持续更新。观察电脑上的指针是否稳定。
- 放大右下角，保持双指间距平移到左上角。旋转屏幕，点「适应屏幕」，检查是否居中、比例正确且边缘完整。
- 先后尝试在手机断开、电脑结束共享、关闭手机 Wi-Fi。每次重新连接都应使用新码并再次获得许可。

反馈时请注明设备和浏览器版本。避免公开包含局域网地址、二维码或私人桌面内容的截图。

## 控制、文件与 Android 反向投屏

- 在空白测试文档中验证单击、双击、右键、拖动、两指滚动和中文输入。放大后再次点击同一目标，撤销控制后检查点击不再改变文档。
- 依次切换高清、均衡和流畅。移动小窗口后检查原位置没有残影，切换显示器方向后重新检查边缘与光标位置。
- 仅传文件时确认没有画面和输入权限。双向传输带中文名称的文件和空文件，以 SHA-256 校验结果。中途取消同名替换，确认旧文件完整。
- Android 端先测试仅投屏。连续旋转并比较 PC 接收画面长宽比，分别从电脑和手机停止一次。需要控制时按系统指引授权，测试点按、滑动、替换输入和单独撤权。结束时检查投屏服务停止、控制权限关闭。
