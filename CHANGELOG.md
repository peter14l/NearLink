# Changelog

All notable changes to **NearLink** are documented in this file.

## [v0.2.0] — 2026-12-05

### Added
- **Auto Wireless ADB + Isolated App Streaming (`scrcpy`)**:
  - Tracks the connected phone's LAN IP (`PeerIpAddress`) in `NearLinkServer` across both **Windows (WinUI 3)** and **Linux (Avalonia)**.
  - Clicking any app tile automatically runs `adb connect <PeerIpAddress>:5555` and launches `scrcpy` with `--new-display=720x1440/280 --no-vd-system-decorations --turn-screen-off --window-width=410 --window-height=820 --start-app=<package>`.
  - Added a **Wireless ADB** setup button in the **Android Apps** header for one-time `adb tcpip 5555` pairing.
- **Single-Instance Enforcement (Windows)**:
  - Added a `Mutex` (`Local\NearLink_SingleInstance_Mutex`) and `EventWaitHandle` (`Local\NearLink_ShowWindow_Event`) in `NearLink.Windows` so relaunching `NearLink.Windows.exe` restores the existing tray window instead of spawning duplicate instances that conflict on port `49153`.
- **Android In-App Streaming & Permissions Helpers**:
  - Added `NearLinkAccessibilityService`, `ScreenMirrorActivity`, and `MediaProjection` groundwork for touch/screen integration.
  - Added **Appear on Top (App Launch)** (`SYSTEM_ALERT_WINDOW`) permission row and tap-to-stream notification fallback.
  - Added an inline **Android 13+ Restricted Settings** guide + **Open NearLink App Info** shortcut in the Permissions card.

### Fixed
- **Notification Popup White Border**: Disabled DWM's default non-client border (`DWMWA_COLOR_NONE`) and enabled dark immersive mode + rounded corners (`DWMWCP_ROUND`) on `NotificationPopupWindow`.
- **Screen Curtain Without Locking**: Replaced `KEYCODE_SLEEP` (`adb shell input keyevent 223`), which locked the phone, with `scrcpy --turn-screen-off` so the physical OLED/LCD turns off without locking Android.
- **Duplicate Background Instances**: Prevented multiple `NearLink.Windows.exe` processes from competing for TCP `49153` / UDP `49152` when minimized to the system tray.

### Full Commit Range
- [`e4d9a56...9c12ade`](https://github.com/peter14l/NearLink/compare/v0.1.0...v0.2.0)

---

## [v0.1.0] — 2026-12-05
- Initial release of **NearLink** (WinUI 3 Windows app, Avalonia Linux app, signed `arm64-v8a` Android companion APK, and GitHub Actions CI/CD).
