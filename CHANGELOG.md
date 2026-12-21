# Changelog

## v1.11 – 2026-12-21

### New
- **Idle timer** (Power on / off tab) – turns off the TV screen (or the TV) after 1–120 minutes without mouse or keyboard, independent of the Windows display timeout; the mouse or a key brings it back.
  - Doesn't turn off while an app or game is fullscreen or a video is playing (two separate switches).
  - Works with video wallpapers (Wallpaper Engine, Lively): the desktop isn't taken for a fullscreen app, and only real input turns the TV back on, so the screen can't go into an off/on loop.
  - Tiny movements of a mouse nobody is touching are ignored.
- **Info icons** – hover over the “i” next to an option to see what it does, without opening the Help tab.
- Help now also explains the Power on / off tab.

## v1.10 – 2026-12-10

### New
- **Help tab** – explains what every TV setting in the app does, so there's no need to search the internet.
- **Gaming and PC tab** – the Game Optimizer settings (VRR, ALLM, Black Stabiliser…) and the PC connection card moved here from the Advanced tab, so the window is shorter.
- **More TV settings** card (Advanced tab), all tested on an OLED42C5:
  - **Video Range** (Auto / Limited / Full) – the HDMI black level; Full for a PC. Read from the TV.
  - **Near Black Detail** and **Expression Enhancer**.
  - **Just Scan** – the whole picture 1:1, without cutting the edges.
  - **Logo Luminance Adjustment** and **Screen Shift** – OLED care for static parts like the taskbar.
  - **Turn on via Wi-Fi / LAN** – lets this app turn the TV on over the network. Read from the TV.

## v1.09 – 2026-12-10

### Fixed
- **PC connection card now works on 2025 TVs.** The v1.08 switches used names the TV ignores; they were replaced with ones tested on an OLED42C5:
  - **Input icon** (PC / Game console) – on newer TVs the PC icon *is* PC mode. Note: it also renames the input, and the TV may reset 4:4:4.
  - **4:4:4 Pass Through** – full 4:4:4 chroma; shows the real state read from the TV.
  - **HDMI Deep Colour** (Off / 4K) – for the current input.

### New
- **Quick Media Switching**, **SIMPLINK (HDMI-CEC)** and **Dolby Vision PC** on the PC connection card – the rest of the TV's HDMI Settings menu.

## v1.08 – 2026-12-10

### New
- **PC connection card** (Advanced tab) – **PC mode (4:4:4)** for full chroma and sharp text, and **HDMI Ultra HD Deep Colour** (needed for 4K 120 Hz and 4:4:4), for the HDMI input the PC is on. Both used to be buried in the TV's menus.
- **Picture mode bar on the Advanced tab** – shows and changes the current picture mode and shows the active profile, so you know which mode the picture-processing settings belong to. Card titles now say what they apply to (“for mode: …” / “for HDMI 1, all picture modes”).
- **Active profile is highlighted** – the profile the TV is on gets an outline; if you changed settings since, it's dashed and marked “modified”.
- **Export and import profiles** – save your own profiles to a file wherever you like (`.lgprofiles` / `.json`) and load them back, e.g. on another PC.

### Improved
- The “SDR content brightness” slider is dimmed with a note while Windows HDR is off (it only works with HDR on).
- “Load from TV” buttons explain what they do (hover over them).

## v1.07 – 2026-12-07

### New
- **Windows HDR and SDR content brightness** (Picture tab, “Windows (this PC)” card) – turn Windows HDR on/off for the TV's display and change “SDR content brightness” without opening Windows settings. Clearly marked as Windows settings, not TV settings.
- **See what's new before updating** – “Update to v…” now opens a window with the changes in every version since yours; update or leave it for later.
- The app checks the service when it starts: if a big Windows update removed or stopped it, the app starts it again or tells you to reinstall it.

### Fixed
- “When Windows turns off the display” is now handled by the service whenever the app isn't running (before only when nobody was signed in), so it also works if Windows signed you in by itself or the app was closed.
- After a restart, when Windows signs you in by itself and the screen is already off, the app no longer turns the TV screen on at start (which only showed “No signal”); it turns the TV on when the display comes back.
- A restart was sometimes taken for a shutdown, so with “turn off at shutdown” on and “at restart” off the TV turned off on a restart. When Windows doesn't say which it is, the TV is now left on.
- Turning the TV off at shutdown didn't work when the service was installed (the network was already down when the service heard about it). The app now does it earlier, while the network still works; the service remains the backup.
- The log now shows every display off/on, what was done about it and why (for example “setting is Do nothing”), and why a shutdown was or wasn't handled.

## v1.06 – 2026-12-03

### Fixed
- On the sign-in screen (e.g. after a restart, before anyone signs in) “When Windows turns off the display” did nothing, so the TV showed “No signal”. The service now handles it there too (the app still handles it once you're signed in).

## v1.05 – 2026-12-02

### New
- **Several TVs** – add more TVs in the connection box (“+ Add TV”) and switch between them. The remote, picture, advanced and information tabs work with the selected TV; turning on/off with the PC (and the service) handles all TVs, each with its own “PC input” check.
- **Follow Windows display settings** (Power on / off tab) – a TV that is disabled as a display in Windows (Win+P, Display settings) isn't turned on with the PC, and enabling or disabling it turns the TV on or off. With several displays you can choose which Windows display each TV is.

## v1.04 – 2026-12-01

### Fixed
- TV model wasn't shown under the connection status on newer firmware (the TV refuses the firmware request with “401 insufficient permissions”, which also blocked the model). Firmware is shown when the TV allows it.
- Information tab didn't show picture mode, HDR signal and other picture info when the TV refused a single setting (e.g. TruMotion in Game mode) – settings are now read one by one.
- Sound mode “movie” is now shown as “Cinema”.

## v1.03 – 2026-12-01

### New
- **Your own picture profiles** – “New profile” saves the current picture settings from the TV under a name; as many profiles as you like, one click to apply, ✕ to delete. Saving with an existing name overwrites it.
- The old single “My profile” is taken over automatically.

## v1.02 – 2026-12-01

### New
- **Check for updates** – link under the version number; checks GitHub Releases once a day and updates with one click (downloads, replaces the exe, restarts).
- **Version number** shown in the window, the tray tooltip and the exe properties.
- **TV model and firmware** shown under the connection status.
- **Gaming and HDMI** (Advanced tab) – all Game Optimizer options that can be changed over the network: VRR & G-Sync, Quick Frame Transport, 144Hz Mode, ALLM, AMD FreeSync Premium, Prevent Input Delay, Reduce Blue Light, Dark Room Mode, Menu Colour, Game Genre, Black / White Stabiliser, Game Contrast, Game Black Level, Game Sharpness, Game Colour Depth.
- The TV doesn't let apps read these options, so the app **remembers the last value it sent** and shows it in italics / as an outlined button.
- Picture modes now use the **same names and order as the TV menu** (Personalised Picture, Vivid, Standard, Auto Power Save, Cinema Home, Cinema, Game Optimizer, FILMMAKER MODE); added Auto Power Save (HDR).

### Fixed
- Window too narrow (cards stacked) when the TV and the main monitor use different Windows scaling; the window also re-sizes when moved to another monitor.
- Advanced tab showed “–” for every picture setting – settings are now read one by one, so one unsupported key doesn't block the rest.
- Game option buttons sent a remote-control key instead of the setting.
- AMD FreeSync Premium didn't switch.
- After changing ALLM the picture settings showed values of another mode – they are read again once the TV has settled.

### Removed
- HDMI Deep Color – on 2024/2025 models the setting has no effect (Game Optimizer turns Deep Colour on automatically).
- QMS-VRR – not in the TV menu.

## v1.0 – 2026-12-01
- First public release.
