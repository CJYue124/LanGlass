# Build and contribute

Use a 64-bit Windows 10 or 11 machine with .NET Framework 4.8. Run this command from the project root in Windows PowerShell.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Add `-PortableOnly` to skip the MSI. The first build downloads [QRCoder 1.10.0](https://www.nuget.org/packages/QRCoder/1.10.0) from NuGet and checks the pinned SHA-256. The build caches tools in `.work` and writes distribution files to `dist`. The app embeds the browser assets and has no runtime dependency on NuGet.

## Where to start

- [Windows host](../src) contains the desktop capture, pairing and input logic.
- [Web client](../web) uses plain HTML, CSS and JavaScript.
- [Android app](../android) shares those web assets and adds Android screen projection.
- [Test instructions](../tests/README.md) cover local and device checks.

## Android build

Set `ANDROID_HOME` to an Android SDK with platform 35 and Build Tools 35.0.1. Put a JDK with `javac`, `jar` and `keytool` on PATH. Run from the project root.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\android\build.ps1
```

The first build downloads Java-WebSocket and SLF4J from Maven Central and verifies the stored hashes. The default output is a development APK, signed with a local test key in `.work`. To sign your own distribution, set `LANGLASS_KEYSTORE`, `LANGLASS_ALIAS` and `LANGLASS_STORE_PASS` in the build environment, using a keystore whose key password matches its store password. Keep the key private and back it up outside the checkout. Updates must use the same signing key.

## Open tasks

- Test touch handling and orientation changes on Android Chrome and iPhone Safari.
- Verify pointer coordinates when secondary displays are above or to the left of the primary display.
- Compare capture speed and small text readability at high resolutions.

Please include reproduction steps, Windows version and browser version in [bug reports](https://github.com/CJYue124/LanGlass/issues). Keep QR codes, IP addresses and private desktop content out of screenshots.

LanGlass is licensed under [GPL-3.0-only](../LICENSE). QRCoder, [Java-WebSocket and SLF4J](../android/licenses) retain their MIT licenses.
