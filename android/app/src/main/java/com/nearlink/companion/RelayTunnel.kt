package com.nearlink.companion

import android.content.Context
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import okio.ByteString.Companion.toByteString
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URLEncoder
import java.util.concurrent.TimeUnit

/**
 * Relay slot handed to this phone by the PC during LAN pairing.
 * url = deployed Cloudflare Worker, room/token = random capability pair.
 */
data class RelayConfig(val url: String, val room: String, val token: String) {
    companion object {
        const val KEY_URL = "relay_url"
        const val KEY_ROOM = "relay_room"
        const val KEY_TOKEN = "relay_token"

        fun load(context: Context): RelayConfig? {
            val prefs = context.getSharedPreferences("nearlink_prefs", Context.MODE_PRIVATE)
            val url = prefs.getString(KEY_URL, null) ?: return null
            val room = prefs.getString(KEY_ROOM, null) ?: return null
            val token = prefs.getString(KEY_TOKEN, null) ?: return null
            if (url.isBlank() || room.isBlank() || token.isBlank()) return null
            return RelayConfig(url, room, token)
        }
    }
}

/**
 * Local loopback socket that pipes bytes to/from a relay WebSocket.
 *
 * The TLS client connects to 127.0.0.1:[localPort] exactly as if it were talking
 * to the PC. TLS and certificate pinning therefore remain end-to-end; this class
 * only moves ciphertext, so the relay cannot read or forge the session.
 */
class RelayTunnel(
    private val config: RelayConfig,
    private val log: (String) -> Unit = {},
) {
    private val client = OkHttpClient.Builder()
        .pingInterval(20, TimeUnit.SECONDS)
        .build()

    private val server = ServerSocket(0, 1, InetAddress.getLoopbackAddress())
    val localPort: Int = server.localPort

    @Volatile private var closed = false
    @Volatile private var socket: Socket? = null

    @Volatile private var webSocket: WebSocket? = null

    init {
        Thread({ acceptLoop() }, "nearlink-relay").apply { isDaemon = true }.start()
    }

    private fun acceptLoop() {
        try {
            val accepted = server.accept()
            accepted.tcpNoDelay = true
            socket = accepted
            log("connecting to relay")
            client.newWebSocket(Request.Builder().url(endpoint()).build(), listener)
        } catch (e: Exception) {
            if (!closed) log("relay accept failed: ${e.message}")
            close()
        }
    }

    private fun endpoint(): String {
        val base = config.url.trimEnd('/')
            .replaceFirst("https://", "wss://")
            .replaceFirst("http://", "ws://")
        val token = URLEncoder.encode(config.token, "UTF-8")
        return "$base/v1/ws/${config.room}?role=phone&token=$token"
    }

    private val listener = object : WebSocketListener() {
        override fun onOpen(webSocket: WebSocket, response: Response) {
            this@RelayTunnel.webSocket = webSocket
            log("relay connected")
            Thread({ pumpToRelay(webSocket) }, "nearlink-relay-tx").apply { isDaemon = true }.start()
        }

        override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
            val out = socket?.getOutputStream() ?: return
            try {
                out.write(bytes.toByteArray())
                out.flush()
            } catch (_: Exception) {
                close()
            }
        }

        override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
            close()
        }

        override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
            close()
        }

        override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
            if (!closed) log("relay failed: ${t.message}")
            close()
        }
    }

    private fun pumpToRelay(ws: WebSocket) {
        try {
            val input = socket?.getInputStream() ?: return
            val buffer = ByteArray(32 * 1024)
            while (!closed) {
                val read = input.read(buffer)
                if (read <= 0) break
                if (!ws.send(buffer.toByteString(0, read))) break
            }
        } catch (_: Exception) {
        } finally {
            close()
        }
    }

    fun close() {
        if (closed) return
        closed = true
        try { webSocket?.close(1000, "bye") } catch (_: Exception) { }
        try { socket?.close() } catch (_: Exception) { }
        try { server.close() } catch (_: Exception) { }
        try { client.dispatcher.executorService.shutdown() } catch (_: Exception) { }
        try { client.connectionPool.evictAll() } catch (_: Exception) { }
    }
}
