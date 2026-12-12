# NearLink

A fast, lightweight, open-source **Phone Link replacement** for **Windows** (native WinUI 3), **Linux** (Avalonia UI — Linux only), and **Android** — built with native UIs, zero WebView2 bloat, and **minimal SSD writes** compared to Microsoft Phone Link.

---

## Why I Built NearLink (Despite Microsoft Phone Link)

My laptop's 150 TBW SSD dropped to **84% health** (~24 TB written) in just 5 months since July. To find out what was burning through the drive, I wrote a real-time Windows I/O monitor and traced the writes down to `svchost.exe [WpnUserService]` hammering `%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db-wal` at **49–162 MB/sec**.

Testing it live revealed the exact trigger:
- **A single incoming Phone Link notification** caused `WpnUserService` to jump by **~180 MB (~90,000 SQLite WAL write ops)**.
- **Three notifications** jumped to **452.84 MB** — even on a freshly reset `wpndatabase.db` and even with Windows Notifications toggled off.
- On top of that, Microsoft Phone Link relies on heavy `msedgewebview2.exe` processes and doesn't support Linux at all.

So I built **NearLink** from scratch to replace Phone Link with **minimal SSD writes** compared to Phone Link's 49–162 MB/sec (~180 MB per notification) write rate, **without** WebView2, and **with** dedicated native apps for **Windows 11 (WinUI 3)** and **Linux (Avalonia UI, Linux only)**. On Windows, you can use **Native Windows Toasts** (with colored app icons and minimal writes compared to Phone Link) or switch to **In-App only mode** for zero `wpndatabase.db` writes, tracked by a live footer counter.

---

## Features

- **Notifications & Floating Popups**:
  - Real-time notification sync with **crisp 96×96 transparent colored Android app icons** and an **app mute list**.
  - On **Windows (WinUI 3)**: **Native Windows Toasts** with the **colored Android app icon**, inline Quick Reply, and Dismiss (minimal disk writes compared to Phone Link's ~180 MB/notification), plus a **Native / In-app toggle** for zero `wpndatabase.db` writes and a live write counter.
  - On **Linux (Avalonia)**: Custom bottom-right floating popup with inline Quick Reply and Dismiss — stored 100% in memory.
- **Phone Controls**:
  - Live battery % and charging state, plus one-click **Ring Phone** (max-volume alarm).
  - One-click **Sound / Vibrate / Silent** and **Do Not Disturb (DND)** toggles.
  - **Now Playing** media metadata + album art, **Media controls**, **Remote Volume slider**, and **automatic two-way Clipboard sync** with last-10 history.
- **File Sharing & Android Share Sheet**:
  - **Drag-and-drop** files directly onto the NearLink window, **chunked binary transfers** with circular progress tracking, and optional Windows Explorer right-click **"Send to Phone via NearLink"**.
  - NearLink appears natively in the **Android Share Sheet** (`ACTION_SEND` / `ACTION_SEND_MULTIPLE`) to send files, photos, or links straight to your PC.
- **Photos Gallery & Camera**:
  - Browse recent gallery thumbnails (`50 / 120 / 250`) with live **Small / Medium / Large** thumbnail sizing, one-click full-resolution download, and **Camera Snapshot**.
- **SMS, Calls & Contacts**:
  - View recent SMS messages, click any message to reply, or compose new SMS.
  - View **Recent Call History** and searchable **Contacts** tab with one-click **Call**, a full **0–9 / \* / # Dialpad**, and **Incoming Call** Answer/Decline banner.
- **Android App Streaming (`scrcpy`)**:
  - Grid view of installed Android apps with **96×96 launcher icons**, **Wireless ADB pairing UI**, and configurable `scrcpy` presets (screen curtain, audio routing, bitrate, FPS, virtual display).
  - Prompts to install `scrcpy` via WinGet if not present on Windows.
- **Seamless Background & Auto-Reconnect**:
  - **Pair once** with a 6-digit PIN; persistent token auth + 3-second auto-reconnect handles restarts and DHCP IP changes automatically.
  - Windows **System Tray** icon + **Run at Windows Startup** (`--minimized`).
  - Android **BootReceiver** + **Unrestricted Background** battery exemption prompt.
- **Works Anywhere (Optional Relay)**:
  - Deploy the free Cloudflare relay once and NearLink keeps working on mobile data or any other Wi-Fi — screen streaming included.
  - Pair only on your home LAN; after that the phone roams over the internet with no accounts and no login.

---

## Use NearLink Anywhere (Optional, Free Relay)

By default NearLink talks directly over your LAN. To also use it on mobile data or
a different Wi-Fi (the same way Phone Link works), route the existing encrypted
session through a tiny relay you deploy yourself on Cloudflare's free plan — no
credit card, no account for NearLink users, and no traffic that the relay can read.

The relay is a **dumb byte pipe**: NearLink's TLS session (with certificate
pinning) runs end-to-end *inside* it, so Cloudflare only ever forwards ciphertext.
Both devices connect **outbound** WebSockets, so NAT, CGNAT and carrier networks
work without port forwarding.

### 1. Deploy the relay (one time, ~1 minute)

```powershell
cd relay
npx wrangler deploy
```

Wrangler prints a URL like `https://nearlink-relay.<you>.workers.dev`. See
[`relay/README.md`](relay/README.md) for free-tier limits and details.

### 2. Point the PC at it

1. Open NearLink on Windows → **Settings**.
2. Paste the worker URL into **Internet relay** and click **Save relay URL**.
3. The status line turns to **Relay tunnel up**.

### 3. Hand the relay slot to the phone (on your LAN)

The relay slot (a random room id + capability token) is handed to the phone
during normal pairing, so **pairing still happens only over your home Wi-Fi** —
the 6-digit PIN never travels over the internet. If you were already paired,
just connect the phone once while both devices are on the same network (or pair
again) to pick up the relay slot.

### 4. Leave the house

The phone now connects directly when it can see the PC on the LAN and falls back
to the relay otherwise. Screen streaming, files, notifications and clipboard work
the same way; the status line reads **(internet)** when the relay is in use.

> The relay is intentionally untrusted. It keeps only the room's capability
> token and can never decrypt or forge a NearLink session.

---

## Tech Stack

| Platform | Stack |
|---|---|
| **Windows Desktop** | WinUI 3 (.NET 10, Mica Alt, Dark Theme, zero WebView2) — [`windows/NearLink.Windows`](windows/NearLink.Windows) |
| **Linux Desktop (Linux only)** | Avalonia UI (.NET 9, Dark Fluent, X11 / Wayland) — [`desktop/NearLink.Avalonia`](desktop/NearLink.Avalonia) |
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
