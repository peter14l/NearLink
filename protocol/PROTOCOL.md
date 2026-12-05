# NearLink Wire Protocol (v1)

## Transport
- **Discovery**: UDP broadcast on port `49152`
- **Control & Events**: TCP on port `49153`
- **Framing**: 4-byte big-endian unsigned integer (`uint32`) payload length followed by UTF-8 JSON bytes.

## Message Envelope
Every message is a JSON object with a `"type"` string field:

### 1. Discovery & Pairing
- `discover` (UDP broadcast):
  `{ "type": "discover", "deviceId": "...", "deviceName": "...", "platform": "windows|android", "tcpPort": 49153, "version": 1 }`
- `hello` (TCP handshake):
  `{ "type": "hello", "deviceId": "...", "deviceName": "...", "platform": "windows|android", "authToken": "..." }`
- `pair_request` / `pair_response`:
  `{ "type": "pair_request", "deviceId": "...", "deviceName": "...", "pin": "123456" }`
  `{ "type": "pair_response", "accepted": true, "authToken": "..." }`

### 2. Device Status & Controls
- `device_status` (Android → Windows):
  `{ "type": "device_status", "batteryPercent": 82, "isCharging": false, "ringerMode": "normal|vibrate|silent", "dndEnabled": false }`
- `set_mode` (Windows → Android):
  `{ "type": "set_mode", "ringerMode": "silent", "dndEnabled": true }`

### 3. Notifications (Zero `wpndatabase.db` Involvement)
- `notification_posted` (Android → Windows):
  `{ "type": "notification_posted", "id": "...", "packageName": "...", "appName": "WhatsApp", "title": "Alex", "text": "Hey!", "timestamp": 1796412000000, "canReply": true }`
- `notification_removed` (Android → Windows):
  `{ "type": "notification_removed", "id": "..." }`
- `notification_reply` (Windows → Android):
  `{ "type": "notification_reply", "id": "...", "replyText": "On my way!" }`
- `notification_dismiss` (Windows → Android):
  `{ "type": "notification_dismiss", "id": "..." }`

### 4. Media & Clipboard
- `media_command` (Windows → Android):
  `{ "type": "media_command", "action": "play_pause|next|prev|vol_up|vol_down" }`
- `clipboard_sync` (Bidirectional):
  `{ "type": "clipboard_sync", "text": "..." }`
