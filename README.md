# LG TV Remote

A Windows app for controlling LG OLED TVs (webOS) over the network: remote control, picture settings, and a replacement for *LG TV Companion* (turns the TV on and off together with the PC).

Tested on the **LG OLED42C5**. It should also work on other 2024/2025 webOS models (C4, G4, C5, G5).

## Screenshots

![Remote](screenshots/remote.jpg)

| Picture | Advanced |
|---|---|
| ![Picture](screenshots/picture.jpg) | ![Advanced](screenshots/advanced.jpg) |

| Gaming and PC | Help |
|---|---|
| ![Gaming and PC](screenshots/gaming.jpg) | ![Help](screenshots/help.jpg) |

| Power on / off | Information |
|---|---|
| ![Power on / off](screenshots/power.jpg) | ![Information](screenshots/information.jpg) |

## Features
- **Remote** – arrows, OK, Back, Home, volume, inputs, power on/off (Wake-on-LAN)
- **Picture** – picture mode, brightness, contrast, color temperature, gamma, quick profiles (PC work, Game, Movie/HDR, Night) and any number of your own named profiles; Windows HDR on/off and SDR content brightness; automatically picks the HDR/Dolby variant of a mode
- **Advanced** – dynamic tone mapping (HGIG), peak brightness, TruMotion, color gamut, noise reduction…; Video Range (HDMI black level), Near Black Detail, Expression Enhancer, Just Scan, OLED care (logo luminance, screen shift), turn on via Wi-Fi / LAN
- **Gaming and PC** – VRR & G-Sync, Quick Frame Transport, 144Hz mode, ALLM, FreeSync, game genre, black/white stabiliser, game contrast, black level, sharpness and colour depth, input delay, blue light, dark room mode; PC connection: input icon (PC mode), 4:4:4 Pass Through, HDMI Deep Colour, Quick Media Switching, SIMPLINK, Dolby Vision PC
- **Help** – what every setting does, in all three languages; also shown when you hover over the “i” next to an option
- **Power on / off** – turn the TV on when the PC starts or wakes, off when it shuts down / restarts / sleeps (separate options), off when Windows turns off the display or after a chosen idle time (own idle timer that works with video wallpapers), only if the TV is on the PC input
- **Several TVs** – switch between TVs; power on/off with the PC handles all of them
- **Follow Windows display settings** – a TV disabled as a display (Win+P) isn't turned on; enabling/disabling it turns the TV on/off
- **Service** – also works on the sign-in screen, before anyone signs in
- **Information** – resolution, refresh rate, HDR, color depth and format, G-Sync/VRR (NVIDIA) and TV status
- Croatian / English / German, light/dark theme following Windows

## Requirements
- Windows 10/11 with .NET Framework 4.8 (already included in Windows)
- Microsoft Edge WebView2 Runtime (included in Windows 11; without it the app falls back to a simple layout)
- On the TV: **General → Devices → External Devices → Turn on via Wi-Fi / LAN**

## Download
Grab `LG_TV_Remote.exe` from [Releases](../../releases) – a single file, no installer. See [CHANGELOG.md](CHANGELOG.md) for what's new.

## Updates
The app checks GitHub Releases of this repository once a day (and when you click **Check for updates** under the version number). If a newer release exists, the link turns into **Update to vX.YY** – one click downloads it, replaces the exe and restarts the app.

To publish a new version:
1. Change `Version` in `Version.cs` (e.g. `1.03`) and build.
2. Create a release with the tag `v1.03` and attach `LG_TV_Remote.zip` (containing `LG_TV_Remote.exe`).

## Building
Requires the [.NET SDK](https://dotnet.microsoft.com/download) (8 or newer) or Visual Studio 2022.

```
dotnet build -c Release
```

The output is a single file: `bin\Release\net48\LG_TV_Remote.exe` (the WebView2 DLLs are embedded in the exe).

## Files
| File | Contents |
|---|---|
| `TvClient.cs` | webOS SSAP client (WebSocket, pairing, commands, Wake-on-LAN, TV discovery) |
| `Manifest.cs` | pairing manifest |
| `MainForm*.cs` | main window, bridge to the HTML UI, picture settings, power handling |
| `Idle.cs` | idle timer |
| `TvService.cs` | Windows service |
| `Info.cs`, `Advanced.cs` | Information tab; TV settings on the Advanced and Gaming and PC tabs |
| `WebUi.cs`, `web/index.html` | HTML/CSS UI hosted in WebView2, including the Help texts and HR/DE translations |
| `Theme.cs`, `UiKit.cs` | theme and fallback WinForms UI |
| `Version.cs` | app version and the GitHub repo used for updates |
| `MultiTv.cs` | several TVs and following the Windows display setup |
| `Updater.cs` | update check and self-update via GitHub Releases |

Settings are stored in `%APPDATA%\LG TV Remote\settings.ini`, the log in `log.txt` in the same folder. Settings from older versions (`%APPDATA%\LG Daljinski\postavke.ini`) are taken over automatically.

## Notes
- The app is not code-signed, so Windows Defender sometimes flags it as suspicious (because of autostart, the service and network scanning). Fix: add the app's folder to Defender exclusions.
- This is not an official LG app.

## Code signing policy
Releases are not signed yet. See the [code signing policy](CODE_SIGNING.md), which also describes privacy: no telemetry, only your TV and the update check on GitHub.

## Credits
- [aiowebostv](https://github.com/home-assistant-libs/aiowebostv) – pairing manifest
- [bscpylgtv](https://github.com/chros73/bscpylgtv) – list of settings and luna commands
- [NVIDIA NVAPI](https://github.com/NVIDIA/nvapi) – G-Sync/VRR info

---
Made in Croatia 🇭🇷
