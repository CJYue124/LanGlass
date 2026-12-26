# Build and contribute

Use a 64-bit Windows 10 or 11 machine with .NET Framework 4.8. Run this command from the project root in Windows PowerShell.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Add `-PortableOnly` to skip the MSI. The first build downloads [QRCoder 1.10.0](https://www.nuget.org/packages/QRCoder/1.10.0) from NuGet and checks the pinned SHA-256. The build caches tools in `.work` and writes distribution files to `dist`. The app embeds the browser assets and has no runtime dependency on NuGet.

## Where to start

- [Windows host](../src) contains the desktop capture, pairing and input logic.
- [Web client](../web) uses plain HTML, CSS and JavaScript.
- [Test instructions](../tests/README.md) cover local and device checks.

## Open tasks

- Test touch handling and orientation changes on Android Chrome and iPhone Safari.
- Verify pointer coordinates when secondary displays are above or to the left of the primary display.
- Compare capture speed and small text readability at high resolutions.

Please include reproduction steps, Windows version and browser version in [bug reports](https://github.com/CJYue124/LanGlass/issues). Keep QR codes, IP addresses and private desktop content out of screenshots.

LanGlass is licensed under [GPL-3.0-only](../LICENSE). QRCoder retains its MIT license.
