# Using LanGlass

[简体中文](guide.md) · [Project home](../README.en.md)

## Connect

Install the Windows MSI and Android APK. Launch 局域网投屏 from the Start menu. On the same IPv4 subnet, the phone lists reachable PCs under 附近的电脑. Select a PC or tap a shortcut under 快捷操作. If just one PC is available, the shortcut selects it for you. Enter the six-digit code from 设备连接.

Choose control (控制电脑), view only (仅观看), file transfer (传文件) or phone mirroring (手机投屏). Approve only requests you initiated. The request expires after 45 seconds. Codes change every five minutes by default and after each connection.

### Discovery and settings

While the device list is visible, the app asks for LanGlass hosts on the local network. Responses contain a local address and port. The app then checks the host name, availability and control policy over HTTPS. Discovery messages contain no pairing codes or screen content.

- **Windows**. Open 设置 → 连接与权限 to rename the PC, select an adapter, change the code lifetime, or switch discovery and control requests on or off. Disabling control requests revokes current control of this PC. Under 画面与文件, choose a default desktop quality and a 15, 24 or 30 fps cap.
- **Android**. Under 设置, change the phone name, discovery, recent devices, saved certificates, viewing quality and the options to keep the screen on or pin the toolbar. Configure Android projection separately at 720p or 1080p and 15 or 30 fps.
- **Recent devices**. The phone can keep up to five names and addresses. It never saves the pairing code. To forget a certificate, open 管理电脑证书.

If no PC appears, check that both devices can reach each other and that 允许发现 is on. Try 刷新 for a single discovery pass even if automatic discovery is disabled. Discovery uses UDP 47331. If broadcasts are unavailable, choose 手动连接 and enter the address shown on the PC, including the port. TLS uses TCP 47321 by default, up to 47330 if occupied. A browser connection is still available through the 二维码 button.

Use a trusted LAN. Close sensitive windows and hide notifications before sharing. Never expose the listening port to the internet.

## Verify the PC certificate

Since v0.5, LanGlass uses HTTPS and encrypted WebSockets for pairing, video, controls and files. Update both apps together. Older plaintext connections are not supported.

The PC generates its own certificate for the selected IP address. Windows protects the private key under your user account. Click the fingerprint at the bottom right of the PC window to see the full SHA-256 value.

- The Android app asks you to compare fingerprints before sending a pairing code to a new or changed certificate. Accept only a match. The app remembers the certificate.
- A browser may warn that the certificate is self-signed. Compare the full fingerprint in the browser's certificate details with the one shown on the PC. Cancel if you cannot check it or the values differ. On Android you can enter the address and code directly in the app. No root installation or changes to system trust are needed.

## Control Windows

Tap, double-tap and long-press for left click, double-click and right click. Drag with one finger. Scroll with two fingers while the full desktop fits on screen. Pinch to zoom, then pan with two fingers. These gestures never change the display settings on the PC.

The default 高清 mode targets 30 fps at up to 1920 × 1080 and preserves aspect ratio. Use 精细 for fine text (up to 2560 × 1600) or 流畅 for slower connections (up to 1280 × 720). The MSI installs the GPU capture module beside the EXE. The app falls back to GDI if desktop duplication is unavailable, for example on a combined desktop spanning several monitors.

Small edits usually travel as lossless patches. During sustained large changes, compatible browsers can switch to H.264 to save bandwidth. When the screen settles, the PC refreshes the full image. Frame rates drop intentionally on an idle desktop.

Tap the bottom handle to reveal the toolbar. Choose 适应 to reset the view, 画质 to change quality or 键盘 to type. Focus the remote text box first, then enter text and tap 发送. Copy and paste shortcuts act on the PC clipboard only. To upgrade a view-only session, choose 申请控制 and approve again on the PC.

Choose 停止控制 on the PC to revoke control. Either device can disconnect. The PC can also use Ctrl + Alt + F9 when that shortcut is available. You cannot interact with LanGlass permission dialogs, the Windows secure desktop or higher-privilege apps.

## Transfer files

Use 传文件 for a session without desktop capture, or open 文件 during a desktop session. Drop files on the connected PC window to send them. Use 文件传输 → 更改位置 to choose the starting folder for the save dialog. Choose one or more files and confirm each on the receiving device. Cancelling stops the queue.

- Phone to PC, up to 2 GB per file. Choose 保存到… to select a path. The PC writes to a temporary file before replacing an existing file you approved.
- PC to phone, up to 128 MB per file. Choose 接收, then 保存到手机 in a browser. The browser manages downloads and duplicate names. The Android app opens a system save picker instead.

## Share Android with the PC

In the Android app, choose 手机投屏, enter the PC code and tap 把手机投到电脑. Approve Android's screen sharing dialog and accept on the PC. Protected content may appear black.

To enable remote gestures, first check 允许电脑操作手机. Android will prompt you to enable the optional accessibility service 局域网投屏 · 手机控制. This is a powerful device permission. Enable it only for a trusted PC, return to the app, then check the box again. The app requests that the service disable itself after the control session.

Use the viewer toolbar to keep the window on top or press F11 for full screen. Esc leaves full screen first. With control enabled, click or drag inside the viewer, use the wheel to scroll or press Esc to go back. The toolbar also has Home and Recents buttons. To **replace the entire contents** of an editable field, focus it on Android, type in the viewer toolbar and press Enter. Password fields, the app's own controls and permission dialogs are excluded.

Android projection targets up to 1920 × 1080 or 1080 × 1920 at 30 fps. It uses the system H.264 codecs with JPEG fallback.

Choose 收起投屏界面 to use another app while sharing. Stop sharing from the app or notification, or close the PC viewer. Disconnect before changing direction and authorize the new session locally.
