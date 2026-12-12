# NearLink relay (free, Cloudflare Workers)

A ~120-line byte relay so the PC and phone can talk on **any network** (mobile
data, CGNAT, hotel Wi-Fi) without a paid server.

The relay is deliberately dumb: it splices two WebSocket connections and never
sees plaintext. NearLink's own TLS session — with the certificate fingerprint
pinned at pairing time — runs end-to-end *through* the tunnel. Even a fully
compromised relay can only deny service; it cannot read traffic or impersonate
either device.

## Deploy (about 3 minutes, free, no credit card)

```powershell
cd relay
npx wrangler login      # opens the browser, sign up for a free Cloudflare account
npx wrangler deploy
```

Wrangler prints a URL like:

```
https://nearlink-relay.<your-subdomain>.workers.dev
```

Paste that URL into **NearLink → Settings → Internet relay → Save relay URL**.
The PC generates a random room id + capability token, and hands both to the phone
during the next LAN connection (or pairing). After that, whenever the phone is not
on your LAN it reconnects through the relay automatically.

Nothing else to configure: no account, no database, no secrets to copy.

## What it costs (Workers Free plan)

Measured against Cloudflare's published limits (December 2026):

| Dimension | Free allowance | What NearLink uses |
| --- | --- | --- |
| Requests | 100,000 / day | 1 per WebSocket connection, plus 1 per 20 *incoming* WebSocket messages. The tunnel splits traffic into ≤32 KB messages, so a ~60 KB screen frame is ~2 messages. 15 fps non-stop for 24 h ≈ 2.6M messages ≈ 130k requests. |
| DO duration | 13,000 GB-s / day | ~0.125 GB × streaming seconds. 24 h of continuous streaming is ~10,800 GB-s. Idle tunnels hibernate and cost nothing. |
| Egress | free | No bandwidth charges. |

A few hours of streaming (or all-day light use) stays comfortably inside the free
tier. Non-stop 24/7 streaming at 15 fps can nudge past the 100k request cap near
the end of the day; the tunnel retries and resumes after the UTC reset, and LAN
mode is unaffected. Lower the frame rate if you plan to stream for many hours.

## Limits worth knowing

- **One phone per PC at a time** — the PC has a single active session, same as
  on LAN.
- **Pairing stays on the LAN.** `pair_request` is rejected when it arrives over
  the tunnel, so the 6-digit PIN is never exposed to the internet.
- **Screen streaming is the first target**, but the tunnel carries the whole
  wire protocol, so notifications/clipboard/SMS work remotely too.
- The room id is 128 random bits plus a 256-bit capability token; both are
  generated on the PC (`%LOCALAPPDATA%\NearLink\relay.json`).

## Local development

```powershell
cd relay
npx wrangler dev
# then use http://127.0.0.1:8787 as the relay URL on the Windows side
```

`wrangler dev` runs the Worker locally. The Windows tunnel accepts `http://` for
this and upgrades it to `ws://`. Android blocks plaintext WebSockets by default,
so phone testing needs a deployed `https://` worker (or a `wss://` tunnel).
