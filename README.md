# NearLink

A fast, lightweight, open-source **Phone Link replacement** for **Windows**, **Linux (Arch / Wayland / X11)**, and **Android** — built with native UIs, zero WebView2 bloat, and **zero SSD write spam**.

---

## Why I Built NearLink (Despite Microsoft Phone Link)

My laptop's 150 TBW SSD dropped to **84% health** (~24 TB written) in just 5 months since July. To find out what was burning through the drive, I wrote a real-time Windows I/O monitor and traced the writes down to `svchost.exe [WpnUserService]` hammering `%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db-wal` at **49–162 MB/sec**.

Testing it live revealed the exact trigger:
- **A single incoming Phone Link notification** caused `WpnUserService` to jump by **~180 MB (~90,000 SQLite WAL write ops)**.
- **Three notifications** jumped to **452.84 MB** — even on a freshly reset `wpndatabase.db` and even with Windows Notifications toggled off.
- On top of that, Microsoft Phone Link relies on heavy `msedgewebview2.exe` processes and doesn't support Linux at all.

So I built **NearLink** from scratch to do everything Phone Link does — **without** touching `wpndatabase.db`, **without** WebView2, and **with** full support for both Windows 11 and Arch Linux.

---

## Features

- **Notifications & Floating Popups**:
  - Real-time notification sync with **actual colored Android app icons**.
  - Custom bottom-right **Acrylic floating popup** on Windows with **inline Quick Reply** and **Dismiss** — stored 100% in memory (zero `wpndatabase.db` SSD writes).
- **Phone Controls**:
  - Live battery % and charging state.
  - One-click **Sound / Vibrate / Silent** and **Do Not Disturb (DND)** toggles.
  - **Media controls** (Prev, Play/Pause, Next, Vol-, Vol+) and **bidirectional Clipboard sync**.
- **File Sharing & Android Share Sheet**:
  - Direct LAN file transfers (PC ↔ Phone) with **circular progress tracking**.
  - NearLink appears natively in the **Android Share Sheet** (`ACTION_SEND` / `ACTION_SEND_MULTIPLE`) to send files, photos, or links straight to your PC.
- **Photos Gallery**:
  - Browse recent gallery thumbnails (`50 / 120 / 250`) with live **Small / Medium / Large** thumbnail sizing and one-click full-resolution download.
- **SMS & Calls**:
  - View recent SMS messages, click any message to reply, or compose new SMS.
  - View **Recent Call History** with one-click **Call**, a full **0–9 / \* / # Dialpad**, and **Incoming Call** Answer/Decline banner.
- **Android App Streaming (`scrcpy`)**:
  - Grid view of installed Android apps with **real launcher icons**.
  - Streams apps in clean phone-proportioned PC windows (`--new-display=720x1440/280 --no-vd-system-decorations`) with an automatic **6-second delayed phone screen curtain**.
  - Prompts to install `scrcpy` via WinGet if not present.
- **Seamless Background & Auto-Reconnect**:
  - **Pair once** with a 6-digit PIN; persistent token auth + 3-second auto-reconnect handles restarts and DHCP IP changes automatically.
  - Windows **System Tray** icon + **Run at Windows Startup** (`--minimized`).
  - Android **BootReceiver** + **Unrestricted Background** battery exemption prompt.

---

## Tech Stack

| Platform | Stack |
|---|---|
| **Windows Desktop** | WinUI 3 (.NET 10, Mica Alt, Dark Theme, zero WebView2) — [`windows/NearLink.Windows`](windows/NearLink.Windows) |
| **Linux Desktop** | Avalonia UI (.NET 9, Dark Fluent, X11 / Wayland) — [`desktop/NearLink.Avalonia`](desktop/NearLink.Avalonia) |
| **Android Companion** | Native Kotlin + Jetpack Compose + Foreground Service (`arm64-v8a`, ~0.86 MB release APK) — [`android`](android) |
| **Wire Protocol** | UDP LAN discovery (`49152`) + length-prefixed JSON over TCP (`49153`) — [`protocol/PROTOCOL.md`](protocol/PROTOCOL.md) |

---

## Building from Source

### Windows (WinUI 3)
```powershell
dotnet build windows\NearLink.Windows\NearLink.Windows.csproj -c Release -p:Platform=x64
```

### Linux / Arch Linux (Avalonia)
```bash
dotnet publish desktop/NearLink.Avalonia/NearLink.Avalonia.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o out/linux-x64
```

### Android (`arm64-v8a` Release APK)
```powershell
gradle -p android assembleRelease
```

---

## CI/CD Releases

[`.github/workflows/release.yml`](.github/workflows/release.yml) automatically builds and publishes:
- `NearLink-win-x64.zip` (WinUI 3)
- `NearLink-linux-x64.tar.gz` (Avalonia for Arch/Linux)
- `NearLink-android-arm64.apk` (Signed `arm64-v8a` APK)
