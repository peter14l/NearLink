/**
 * NearLink relay — a dumb, untrusted byte pipe.
 *
 * Both the PC and the phone open an outbound WebSocket to the same room and this
 * object forwards binary frames between them. The NearLink TLS session runs
 * end-to-end *inside* the tunnel, so the relay never sees plaintext and cannot
 * impersonate either device (it does not have the pinned certificate key).
 *
 * Deploy with: npx wrangler deploy
 */

const ROOM_RE = /^\/v1\/ws\/([A-Za-z0-9_-]{16,64})$/;

export default {
  async fetch(request, env) {
    const url = new URL(request.url);

    if (url.pathname === "/healthz") {
      return new Response("ok", { headers: { "content-type": "text/plain" } });
    }

    const match = ROOM_RE.exec(url.pathname);
    if (!match) {
      return new Response("not found", { status: 404 });
    }
    if (request.headers.get("Upgrade") !== "websocket") {
      return new Response("expected websocket", { status: 426 });
    }

    const room = env.ROOM.get(env.ROOM.idFromName(match[1]));
    return room.fetch(request);
  },
};

export class RelayRoom {
  constructor(state) {
    this.state = state;
  }

  async fetch(request) {
    const url = new URL(request.url);
    const role = url.searchParams.get("role") === "phone" ? "phone" : "pc";
    const token = url.searchParams.get("token") ?? "";

    if (token.length < 16) {
      return new Response("bad token", { status: 400 });
    }

    // The first device to claim the room fixes the capability token. A second
    // device can only join if it presents the same token, so a guessed room id
    // is not enough to steal the slot.
    const saved = await this.state.storage.get("token");
    if (saved === undefined) {
      await this.state.storage.put("token", token);
    } else if (saved !== token) {
      return new Response("forbidden", { status: 403 });
    }

    // Only one live socket per role. A reconnecting PC replaces its old socket
    // without tearing down the phone's session.
    for (const socket of this.state.getWebSockets()) {
      const attachment = socket.deserializeAttachment() || {};
      if (attachment.role !== role) continue;
      try {
        socket.serializeAttachment({ ...attachment, replaced: true });
        socket.close(4000, "replaced");
      } catch (_) {
        // already gone
      }
    }

    const pair = new WebSocketPair();
    const [client, server] = Object.values(pair);
    this.state.acceptWebSocket(server, [role]);
    server.serializeAttachment({ role });
    return new Response(null, { status: 101, webSocket: client });
  }

  webSocketMessage(ws, message) {
    const me = ws.deserializeAttachment() || {};
    for (const peer of this.state.getWebSockets()) {
      if (peer === ws) continue;
      const them = peer.deserializeAttachment() || {};
      if (them.role === me.role) continue;
      try {
        peer.send(message);
      } catch (_) {
        // peer vanished between the check and the send
      }
    }
  }

  webSocketClose(ws, code, reason) {
    const me = ws.deserializeAttachment() || {};
    if (me.replaced) return;
    for (const peer of this.state.getWebSockets()) {
      if (peer === ws) continue;
      const them = peer.deserializeAttachment() || {};
      if (them.role === me.role) continue;
      try {
        peer.close(1011, "peer disconnected");
      } catch (_) {
        // already gone
      }
    }
  }

  webSocketError(ws) {
    this.webSocketClose(ws, 1011, "error");
  }
}
