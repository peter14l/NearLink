# NearLink — Bug Analysis & Enhancement Report

## 1. Why There Is a Blue Opaque Background Behind App Icons

In both [MainPage.xaml](file:///C:/Users/LOQ/NearLink/windows/NearLink.Windows/MainPage.xaml) (Windows) and [MainWindow.axaml](file:///C:/Users/LOQ/NearLink/desktop/NearLink.Avalonia/MainWindow.axaml) (Linux), the icon container `<Border>` sets:

- **Windows**: `Background="{ThemeResource AccentFillColorDefaultBrush}"`
- **Linux**: `Background="#4F8CFF"`

Android app icons are exported as `48x48` PNGs with transparent padding/rounded corners. Because the `<Border>` behind `<Image>` is always filled with the solid accent blue, that blue shows through around every transparent or shaped icon.

**Planned Fix**:
- Change the `<Border>` background to `Transparent` when an icon is loaded (or use `SubtleFillColorSecondaryBrush` / `#1E2430`), and only show the accent-colored `Initial` fallback badge when `IconImage` / `AppIconImage` is `null`.

---

## 2. Features & Enhancements to Beat Microsoft Phone Link

### A. Reliability, Performance & Polish (Quick Wins)
1. **Transparent App Icons + Higher-Res (96×96) Icons**:
   - Upgrade Android icon export from `48x48` to `96x96` PNG and remove the blue backing so icons look razor-sharp on high-DPI displays.
2. **True End-to-End Encryption (TLS / AES-GCM)**:
   - Currently the LAN TCP stream uses a pairing `authToken` over plaintext TCP. Wrapping the socket in **TLS** (or AES-256-GCM using the pairing key) protects notifications, SMS, and files on shared/public Wi-Fi.
3. **Resilient Auto-Discovery (mDNS + Subnet Scan Fallback)**:
   - Pair UDP broadcast with **mDNS (`_nearlink._tcp`)** so discovery works reliably even when routers block `255.255.255.255` broadcasts.
4. **Notification Grouping, App Filtering & Do-Not-Mirror List**:
   - Let users mute specific Android apps (e.g., Spotify media bar, background download progress) from ever popping up on PC.
   - Group multiple messages from the same chat/sender cleanly.

### B. Features Microsoft Phone Link Doesn't Have
5. **Cross-Platform Sync (Windows ↔ Arch Linux ↔ Android)**:
   - Already working in NearLink — keep full parity between WinUI 3 and Avalonia.
6. **Automatic Bidirectional Clipboard History**:
   - Instead of clicking "Send Clipboard", automatically watch clipboard changes on both PC and phone (with a pause/privacy toggle and last-10 clipboard history list).
7. **Drag-and-Drop Anywhere File Transfer + Folder / Multi-File Queue**:
   - Drop files/folders directly onto the NearLink window (or right-click **"Send to Phone via NearLink"** in Windows Explorer context menu).
   - Stream large files in **chunked binary frames** instead of base64 JSON (cuts memory/CPU overhead by ~33% and supports multi-GB files).
8. **Shared Media / Audio Playback Sync + Remote Volume Slider**:
   - Show current **Now Playing** track title, artist, and album art in the left Phone Hero Card, plus a smooth volume slider.
9. **Battery & Thermal Alerts + "Find My Phone" Ring**:
   - One-click **"Ring Phone"** (plays max-volume alarm even if phone is on Silent/Vibrate) and PC toast when phone hits **100% charged** or **< 15% battery**.
10. **Wireless ADB Manager & Multi-App Streaming Presets**:
    - Built-in **Wireless Debugging (API 30+ `adb pair`)** UI inside NearLink so you never need a USB cable even once.
    - Configurable `scrcpy` presets per user: toggle **Screen Curtain** (`--turn-screen-off`), **Audio Output** (PC vs Phone vs Both via `--audio-dup`), and **Window Size / FPS / Bitrate**.
11. **Remote Camera / Webcam Mode**:
    - Use your phone's rear camera as a high-quality PC webcam or quick document scanner into NearLink.
12. **Zero-`wpndatabase.db` Guarantee (Optional Toast Mode Toggle)**:
    - Add a Settings toggle between **Native Windows Toasts** (`AppNotificationManager`) and **Built-in Minimal Popup** (zero `WpnUserService` disk writes), plus a live **SSD Write Counter** right in NearLink's footer.

---

## 3. Suggested Priority Order

| Priority | Item | Impact |
|---|---|---|
| **P0** | Fix blue icon background + 96×96 crisp icons | Immediate visual polish |
| **P0** | Chunked binary file transfer + drag-and-drop | Faster large transfers, lower RAM |
| **P1** | Auto-clipboard sync + Now Playing media metadata | Daily-driver convenience |
| **P1** | Notification app mute list + "Find My Phone" ring | Beats Phone Link UX |
| **P1** | `scrcpy` audio/curtain/bitrate toggles + Wireless `adb pair` UI | Zero-USB app streaming |
| **P2** | TLS encryption + Explorer right-click "Send to Phone" | Security & OS integration |

Reply with which items (or priorities) you want me to implement first.
