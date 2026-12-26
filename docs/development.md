# Build and contribute

Use 64-bit Windows 10 or 11 and .NET Framework 4.8. For accelerated capture install the Visual Studio C++ x64 build tools and Windows SDK (including fxc). Run this command from the project root in Windows PowerShell.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -InstallerOnly
```

The Windows release uses the MSI. For a build without the C++ tools add `-Basic` to use the GDI fallback. The normal installer includes `LanGlass.Video.dll`, built from [the native sources](../native) with the C++ runtime linked statically. Omit `-InstallerOnly` if you also need a ZIP for local testing. Keep the video DLL beside the EXE. The first build downloads [QRCoder 1.10.0](https://www.nuget.org/packages/QRCoder/1.10.0) from NuGet and checks the pinned SHA-256. The build caches tools in `.work` and writes distribution files to `dist`. The app embeds the browser assets and has no runtime dependency on NuGet.

## Where to start

- [Windows host](../src) contains desktop capture, pairing, TLS, and input logic. The per-address certificate is protected by Windows DPAPI under the current user's local application data folder. Never publish the certificate store.
- [Android app](../android) has native screens for device discovery, settings, pairing and phone projection. The viewer loads the [bundled display and file UI](../web) from its APK. Only the native socket can reach the verified PC.
- [Discovery](../src/Discovery.cs) replies to a versioned UDP request on port 47331. Only the address and port travel in the reply. Availability, the device name and control policy are fetched from `/device` over HTTPS. These hints never grant access.
- [Test instructions](../tests/README.md) cover local and device checks.

## Android build

Set `ANDROID_HOME` to an Android SDK with platform 35 and Build Tools 35.0.1. Put a JDK with `javac`, `jar` and `keytool` on PATH. Run from the project root.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\android\build.ps1
```

The first build downloads Java-WebSocket and SLF4J from Maven Central and verifies the stored hashes. The default output is a development APK, signed with a local test key in `.work`. To sign your own distribution, set `LANGLASS_KEYSTORE`, `LANGLASS_ALIAS` and `LANGLASS_STORE_PASS` in the build environment, using a keystore whose key password matches its store password. Keep the key private and back it up outside the checkout. Updates must use the same signing key.

## Open tasks

- Check discovery on physical Wi-Fi, especially on routers with broadcast filtering.
- Verify pointer coordinates when secondary displays are above or to the left of the primary display.
- Compare capture speed and small text readability at high resolutions.

Please include reproduction steps, Windows version and browser version in [bug reports](https://github.com/CJYue124/LanGlass/issues). Keep QR codes, IP addresses and private desktop content out of screenshots.

LanGlass is licensed under [GPL-3.0-only](../LICENSE). QRCoder, [Java-WebSocket and SLF4J](../android/licenses) retain their MIT licenses.
