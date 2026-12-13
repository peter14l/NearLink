package com.nearlink.companion

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.app.WallpaperManager
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ContentUris
import android.content.ContentValues
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageFormat
import android.graphics.PixelFormat
import android.graphics.SurfaceTexture
import android.hardware.Camera
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.AudioManager
import android.media.Image
import android.media.ImageReader
import android.media.Ringtone
import android.media.RingtoneManager
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.BatteryManager
import android.os.Build
import android.os.Environment
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import android.provider.CallLog
import android.provider.ContactsContract
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.provider.Settings
import android.provider.Telephony
import android.telecom.TelecomManager
import android.telephony.PhoneStateListener
import android.telephony.SmsManager
import android.telephony.TelephonyCallback
import android.telephony.TelephonyManager
import android.util.Base64
import android.util.Log
import android.util.Size
import android.view.KeyEvent
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.Socket
import java.net.URLEncoder
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.cert.X509Certificate
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager
import java.util.concurrent.ConcurrentLinkedDeque

data class TransferRecord(
    val name: String,
    val size: Long,
    val direction: String,
    val status: String,
    val timestamp: Long,
    val path: String? = null
)

data class FileItem(
    val name: String,
    val path: String,
    val size: Long,
    val isDirectory: Boolean,
    val isImage: Boolean
)

data class NotificationItem(
    val packageName: String,
    val appLabel: String,
    val title: String,
    val text: String,
    val time: Long,
    val iconB64: String?
)

class NearLinkService : Service() {

    companion object {
        const val ACTION_CONNECT = "com.nearlink.CONNECT"
        const val ACTION_DISCONNECT = "com.nearlink.DISCONNECT"
        const val ACTION_FORGET = "com.nearlink.FORGET"
        const val ACTION_SEND_CLIPBOARD = "com.nearlink.SEND_CLIPBOARD"
        const val ACTION_SEND_FILE = "com.nearlink.SEND_FILE"
        const val ACTION_START_PROJECTION = "com.nearlink.START_PROJECTION"
        const val ACTION_CAPTURE_SCREENSHOT = "com.nearlink.CAPTURE_SCREENSHOT"
        const val ACTION_PING_PC = "com.nearlink.PING_PC"
        const val EXTRA_HOST = "host"
        const val EXTRA_PIN = "pin"
        const val EXTRA_FILE_URI = "file_uri"
        const val EXTRA_RESULT_CODE = "result_code"
        const val EXTRA_RESULT_DATA = "result_data"

        private const val PREFS_NAME = "nearlink_prefs"
        private const val KEY_PC_ID = "pc_id"
        private const val KEY_PC_NAME = "pc_name"
        private const val KEY_PC_HOST = "pc_host"
        private const val KEY_AUTH_TOKEN = "auth_token"
        private const val KEY_CERT_FP = "server_cert_fp"
        private const val KEY_MUTED_APPS = "muted_apps"
        private const val KEY_LAST_TRANSPORT = "last_transport"
        private const val RELAY_HOST = "127.0.0.1"
        private const val CHUNK_SIZE = 512 * 1024

        private const val CHANNEL_ID = "nearlink_service"
        private const val NOTIF_ID = 1001
        private const val DISCOVERY_UDP_PORT = 49152
        const val CONTROL_TCP_PORT = 49153

        @Volatile
        var isConnected = false
            private set

        @Volatile
        var discoveredHost: String? = null
            private set

        @Volatile
        var pairedPcName: String? = null
            private set

        @Volatile
        var lastStatusText: String = "Disconnected"
            private set

        @Volatile
        var transferFileName: String? = null
            private set

        @Volatile
        var transferDirection: String? = null
            private set

        @Volatile
        var transferProgress: Float = 0f
            private set

        @Volatile
        var instance: NearLinkService? = null

        var onStateChanged: (() -> Unit)? = null

        private const val MAX_TRANSFER_HISTORY = 100
        private val transferHistory = ConcurrentLinkedDeque<TransferRecord>()

        private var screenshotImageReader: ImageReader? = null
        private var screenshotResultCode = 0
        private var screenshotResultData: Intent? = null

        fun addTransferRecord(name: String, size: Long, direction: String, status: String, path: String? = null) {
            val rec = TransferRecord(name, size, direction, status, System.currentTimeMillis(), path)
            transferHistory.addFirst(rec)
            while (transferHistory.size > MAX_TRANSFER_HISTORY) transferHistory.removeLast()
        }

        fun getTransferHistory(): List<TransferRecord> = transferHistory.toList()

        fun getPairingQrData(context: Context): String {
            val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            val host = prefs.getString(KEY_PC_HOST, "")
            val token = prefs.getString(KEY_AUTH_TOKEN, "")
            return "nearlink://pair?host=${host.orEmpty()}&port=$CONTROL_TCP_PORT&token=${token.orEmpty()}&name=${URLEncoder.encode(Build.MODEL, Charsets.UTF_8.name())}"
        }

        fun pingPc(host: String, port: Int): Long? {
            return runCatching {
                val start = System.currentTimeMillis()
                Socket().use { sock ->
                    sock.connect(InetSocketAddress(host, port), 3000)
                }
                System.currentTimeMillis() - start
            }.getOrNull()
        }

        fun listFilesInDir(dirPath: String?): List<FileItem> {
            val dir = File(dirPath ?: Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS).absolutePath)
            if (!dir.exists() || !dir.isDirectory) return emptyList()
            return dir.listFiles()?.map { f ->
                FileItem(
                    name = f.name,
                    path = f.absolutePath,
                    size = f.length(),
                    isDirectory = f.isDirectory,
                    isImage = f.name.lowercase().endsWith(".jpg") ||
                        f.name.lowercase().endsWith(".jpeg") ||
                        f.name.lowercase().endsWith(".png") ||
                        f.name.lowercase().endsWith(".webp")
                )
            } ?: emptyList()
        }

        fun getRecentNotifications(): List<NotificationItem> =
            NearLinkNotificationListener.recentNotifications()

        fun sendIfConnected(json: JSONObject) {
            instance?.enqueueSend(json)
        }

        fun isPackageMuted(context: Context, pkg: String): Boolean {
            if (pkg.isBlank()) return false
            val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            val raw = prefs.getString(KEY_MUTED_APPS, null) ?: return false
            return raw.split('\n').any { it.equals(pkg, ignoreCase = true) }
        }

        fun setMutedApps(context: Context, packages: List<String>) {
            val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            prefs.edit().putString(KEY_MUTED_APPS, packages.distinct().joinToString("\n")).apply()
        }

        fun mutedApps(context: Context): List<String> {
            val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            return (prefs.getString(KEY_MUTED_APPS, null) ?: "").split('\n').filter { it.isNotBlank() }
        }

        /** Extracts Now Playing metadata from a transport notification and mirrors it to the PC. */
        fun emitMediaState(extras: android.os.Bundle, title: String, text: String) {
            val artist = extras.getCharSequence(Notification.EXTRA_SUB_TEXT)?.toString()
                ?: extras.getCharSequence(Notification.EXTRA_TEXT)?.toString().orEmpty()
            val album = extras.getCharSequence(Notification.EXTRA_INFO_TEXT)?.toString().orEmpty()
            val art = extras.getParcelable<Bitmap>(Notification.EXTRA_LARGE_ICON_BIG)
                ?: extras.getParcelable<Bitmap>(Notification.EXTRA_LARGE_ICON)
            val playing = extras.getBoolean(Notification.EXTRA_PROGRESS_INDETERMINATE, true)
            val msg = JSONObject().apply {
                put("type", "media_state")
                put("mediaTitle", title)
                put("mediaArtist", artist)
                put("mediaAlbum", album)
                put("mediaIsPlaying", playing)
                if (art != null) {
                    try {
                        val baos = ByteArrayOutputStream()
                        art.compress(Bitmap.CompressFormat.JPEG, 80, baos)
                        put("mediaArtBase64", Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP))
                    } catch (_: Exception) {
                    }
                }
            }
            sendIfConnected(msg)
        }
    }

    private val ioExecutor = Executors.newSingleThreadExecutor()
    private val sendExecutor = Executors.newSingleThreadExecutor()
    private val discoveryRunning = AtomicBoolean(false)
    private val reconnectRunning = AtomicBoolean(false)
    private val mainHandler = Handler(Looper.getMainLooper())

    @Volatile
    private var socket: Socket? = null

    @Volatile
    private var outputStream: DataOutputStream? = null

    private var telephonyCallback: Any? = null
    private var mediaProjection: MediaProjection? = null
    private var virtualDisplay: VirtualDisplay? = null
    private var imageReader: ImageReader? = null
    private var screenshotImageReader: ImageReader? = null
    private var lastFrameMs: Long = 0L
    private var ringtone: Ringtone? = null
    private var camera: Camera? = null
    private var clipboardListener: ClipboardManager.OnPrimaryClipChangedListener? = null
    private var lastClipboardText: String? = null
    private var clipboardWatchEnabled = true
    private val inboundChunks = HashMap<String, File>()
    private var tlsEnabled = true
    private var batteryReceiver: BroadcastReceiver? = null
    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null

    override fun onCreate() {
        super.onCreate()
        instance = this
        acquireKeepAliveLocks()
        createNotificationChannel()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(NOTIF_ID, buildNotification("Waiting to pair..."), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        } else {
            startForeground(NOTIF_ID, buildNotification("Waiting to pair..."))
        }
        val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        pairedPcName = prefs.getString(KEY_PC_NAME, null)
        val savedHost = prefs.getString(KEY_PC_HOST, null)
        val savedToken = prefs.getString(KEY_AUTH_TOKEN, null)
        startDiscoveryListener()
        startAutoReconnectLoop()
        registerCallStateListener()
        startClipboardWatcher()
        registerBatteryReceiver()
        if (!savedToken.isNullOrBlank()) {
            // Away-from-home restarts should jump straight back to the relay.
            forceRelayNext = prefs.getString(KEY_LAST_TRANSPORT, null) == "relay"
            val relay = RelayConfig.load(this)
            if (forceRelayNext && relay != null) {
                connectWithToken(savedHost ?: RELAY_HOST, savedToken, viaRelay = true)
            } else if (!savedHost.isNullOrBlank()) {
                connectWithToken(savedHost, savedToken)
            } else if (relay != null) {
                connectWithToken(RELAY_HOST, savedToken, viaRelay = true)
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_CONNECT -> {
                val host = intent.getStringExtra(EXTRA_HOST).orEmpty().trim()
                val pin = intent.getStringExtra(EXTRA_PIN).orEmpty().trim()
                if (host.isNotEmpty() && pin.isNotEmpty()) {
                    connectWithPin(host, pin)
                } else {
                    val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                    val savedHost = host.ifEmpty { prefs.getString(KEY_PC_HOST, "").orEmpty() }
                    val savedToken = prefs.getString(KEY_AUTH_TOKEN, null)
                    if (!savedToken.isNullOrBlank()) {
                        if (savedHost.isNotEmpty()) {
                            connectWithToken(savedHost, savedToken)
                        } else if (RelayConfig.load(this) != null) {
                            connectWithToken(RELAY_HOST, savedToken, viaRelay = true)
                        }
                    }
                }
            }
            ACTION_DISCONNECT -> disconnect()
            ACTION_FORGET -> forgetPairedPc()
            ACTION_SEND_CLIPBOARD -> sendCurrentClipboard()
            ACTION_SEND_FILE -> {
                val uriStr = intent.getStringExtra(EXTRA_FILE_URI)
                if (!uriStr.isNullOrBlank()) {
                    sendFileUri(Uri.parse(uriStr))
                }
            }
            ACTION_START_PROJECTION -> {
                val code = intent.getIntExtra(EXTRA_RESULT_CODE, 0)
                @Suppress("DEPRECATION")
                val data = intent.getParcelableExtra<Intent>(EXTRA_RESULT_DATA)
                if (data != null) {
                    beginMediaProjection(code, data)
                }
            }
            ACTION_CAPTURE_SCREENSHOT -> {
                val code = intent.getIntExtra(EXTRA_RESULT_CODE, 0)
                @Suppress("DEPRECATION")
                val data = intent.getParcelableExtra<Intent>(EXTRA_RESULT_DATA)
                if (data != null) captureSingleScreenshot(code, data)
            }
            ACTION_PING_PC -> {
                val host = intent.getStringExtra(EXTRA_HOST).orEmpty()
                val port = intent.getIntExtra("port", CONTROL_TCP_PORT)
                val latency = pingPc(host, port)
                updateStatus(if (latency != null) "Ping $host: ${latency}ms" else "Ping $host: failed", isConnected)
            }
        }
        return START_STICKY
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onDestroy() {
        discoveryRunning.set(false)
        reconnectRunning.set(false)
        stopScreenStream()
        stopRingtone()
        stopClipboardWatcher()
        releaseCamera()
        inboundChunks.values.forEach { runCatching { it.delete() } }
        inboundChunks.clear()
        unregisterCallStateListener()
        unregisterBatteryReceiver()
        disconnect()
        releaseKeepAliveLocks()
        ioExecutor.shutdownNow()
        sendExecutor.shutdownNow()
        instance = null
        super.onDestroy()
    }

    private fun acquireKeepAliveLocks() {
        try {
            val pm = getSystemService(Context.POWER_SERVICE) as PowerManager
            wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "NearLink::ConnectionLock").apply {
                setReferenceCounted(false)
                acquire()
            }
        } catch (_: Exception) {
        }
        try {
            val wm = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
            val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                WifiManager.WIFI_MODE_FULL_LOW_LATENCY
            } else {
                @Suppress("DEPRECATION")
                WifiManager.WIFI_MODE_FULL_HIGH_PERF
            }
            wifiLock = wm.createWifiLock(mode, "NearLink::WifiLock").apply {
                setReferenceCounted(false)
                acquire()
            }
        } catch (_: Exception) {
        }
    }

    private fun releaseKeepAliveLocks() {
        try {
            if (wakeLock?.isHeld == true) wakeLock?.release()
        } catch (_: Exception) {
        }
        wakeLock = null
        try {
            if (wifiLock?.isHeld == true) wifiLock?.release()
        } catch (_: Exception) {
        }
        wifiLock = null
    }

    private fun startAutoReconnectLoop() {
        if (!reconnectRunning.compareAndSet(false, true)) return
        Thread {
            while (reconnectRunning.get()) {
                try {
                    Thread.sleep(3000)
                    if (!isConnected && !isConnecting) {
                        val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                        val savedHost = prefs.getString(KEY_PC_HOST, null)
                        val savedToken = prefs.getString(KEY_AUTH_TOKEN, null)
                        if (!savedToken.isNullOrBlank()) {
                            // Prefer the LAN; fall back to the relay once a LAN
                            // attempt has failed or no LAN address is known.
                            val relay = RelayConfig.load(this)
                            val useRelay = (forceRelayNext || savedHost.isNullOrBlank()) && relay != null
                            if (useRelay) {
                                connectWithToken(RELAY_HOST, savedToken, viaRelay = true)
                            } else if (!savedHost.isNullOrBlank()) {
                                connectWithToken(savedHost, savedToken)
                            }
                        }
                    } else if (isConnected && lastRxTimeMs > 0L && System.currentTimeMillis() - lastRxTimeMs > 12000L) {
                        // Probe half-open TCP socket when no heartbeat has arrived recently
                        enqueueSend(JSONObject().put("type", "ping"))
                    }
                } catch (_: InterruptedException) {
                    break
                } catch (_: Exception) {
                }
            }
        }.start()
    }

    private fun startDiscoveryListener() {
        if (!discoveryRunning.compareAndSet(false, true)) return
        Thread {
            try {
                DatagramSocket(DISCOVERY_UDP_PORT).use { udp ->
                    udp.soTimeout = 3000
                    val buf = ByteArray(2048)
                    while (discoveryRunning.get()) {
                        try {
                            val packet = DatagramPacket(buf, buf.size)
                            udp.receive(packet)
                            val raw = String(packet.data, 0, packet.length, Charsets.UTF_8)
                            val json = JSONObject(raw)
                            val plat = json.optString("platform")
                            if (json.optString("type") == "discover" && (plat == "windows" || plat == "linux")) {
                                val pcIp = packet.address.hostAddress
                                val pcId = json.optString("deviceId", "")
                                val pcSessionId = json.optString("sessionId", "")
                                discoveredHost = pcIp
                                val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                                val savedId = prefs.getString(KEY_PC_ID, null)
                                val savedToken = prefs.getString(KEY_AUTH_TOKEN, null)
                                if (pcIp != null && savedId == pcId && !savedToken.isNullOrBlank()) {
                                    val sessionChanged = pcSessionId.isNotEmpty() && lastPcSessionId != null && pcSessionId != lastPcSessionId
                                    val rxStale = isConnected && lastRxTimeMs > 0L && (System.currentTimeMillis() - lastRxTimeMs > 8000L)
                                    if (!isConnected && !isConnecting) {
                                        if (pcSessionId.isNotEmpty()) lastPcSessionId = pcSessionId
                                        prefs.edit().putString(KEY_PC_HOST, pcIp).apply()
                                        connectWithToken(pcIp, savedToken)
                                    } else if (sessionChanged || rxStale) {
                                        Log.i("NearLink", "PC restarted or socket stale (sessionChanged=$sessionChanged, rxStale=$rxStale), reconnecting")
                                        lastPcSessionId = pcSessionId.ifEmpty { lastPcSessionId }
                                        prefs.edit().putString(KEY_PC_HOST, pcIp).apply()
                                        disconnectInternal()
                                        updateStatus("Reconnecting...", false)
                                        connectWithToken(pcIp, savedToken)
                                    } else if (isConnected && forceRelayNext) {
                                        // The paired PC is reachable directly again: prefer the
                                        // LAN over cellular to save data and cut latency.
                                        Log.i("NearLink", "PC reachable on LAN, switching off relay")
                                        prefs.edit().putString(KEY_PC_HOST, pcIp).apply()
                                        disconnectInternal()
                                        updateStatus("Switching to LAN...", false)
                                        connectWithToken(pcIp, savedToken)
                                    } else if (pcSessionId.isNotEmpty() && lastPcSessionId == null) {
                                        lastPcSessionId = pcSessionId
                                    }
                                }
                                mainHandler.post { onStateChanged?.invoke() }
                            }
                        } catch (_: Exception) {
                        }
                    }
                }
            } catch (_: Exception) {
            }
        }.start()
    }

    private fun connectWithPin(host: String, pin: String) = connectInternal(host, pin = pin, authToken = null)
    private fun connectWithToken(host: String, authToken: String, viaRelay: Boolean = false) =
        connectInternal(host, pin = null, authToken = authToken, viaRelay = viaRelay)

    @Volatile private var isConnecting = false
    @Volatile private var lastRxTimeMs = 0L
    @Volatile private var lastPcSessionId: String? = null
    @Volatile private var relayTunnel: RelayTunnel? = null
    @Volatile private var forceRelayNext = false

    /** NearLink uses a self-signed certificate on the desktop side, pinned by SHA-256 fingerprint on pairing. */
    private fun createTlsSocket(allowNewCert: Boolean): SSLSocket {
        val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        val pinnedFp = prefs.getString(KEY_CERT_FP, null)
        val trustPinned = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {}
            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                val cert = chain?.firstOrNull() ?: throw java.security.cert.CertificateException("No server certificate")
                val fp = java.security.MessageDigest.getInstance("SHA-256")
                    .digest(cert.encoded)
                    .joinToString("") { "%02x".format(it) }
                if (allowNewCert || pinnedFp.isNullOrEmpty()) {
                    prefs.edit().putString(KEY_CERT_FP, fp).apply()
                } else if (fp != pinnedFp) {
                    throw java.security.cert.CertificateException("Server certificate fingerprint mismatch")
                }
            }
            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        val ctx = SSLContext.getInstance("TLS")
        ctx.init(null, arrayOf<TrustManager>(trustPinned), java.security.SecureRandom())
        val factory = ctx.socketFactory
        val sock = factory.createSocket() as SSLSocket
        sock.enabledProtocols = arrayOf("TLSv1.2", "TLSv1.3")
        return sock
    }

    private fun forgetPairedPc() {
        getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE).edit().clear().apply()
        pairedPcName = null
        disconnectInternal()
        disconnect()
    }

    private fun connectInternal(host: String, pin: String?, authToken: String?, viaRelay: Boolean = false) {
        if (isConnecting && pin == null) return
        isConnecting = true
        ioExecutor.execute {
            disconnectInternal()
            Log.i("NearLink", "Connecting to $host (pin=${pin != null}, token=${authToken != null}, relay=$viaRelay)")
            updateStatus(if (viaRelay) "Connecting via internet relay..." else "Connecting to $host...", false)
            var tunnel: RelayTunnel? = null
            try {
                var targetHost = host
                var targetPort = CONTROL_TCP_PORT
                if (viaRelay) {
                    val cfg = RelayConfig.load(this@NearLinkService)
                        ?: throw IllegalStateException("Relay is not configured")
                    tunnel = RelayTunnel(cfg) { msg -> Log.i("NearLink", "Relay: $msg") }
                    relayTunnel = tunnel
                    targetHost = RELAY_HOST
                    targetPort = tunnel.localPort
                }

                val sock = createTlsSocket(allowNewCert = pin != null)
                sock.connect(InetSocketAddress(targetHost, targetPort), 5000)
                sock.tcpNoDelay = true
                sock.soTimeout = 15000
                sock.startHandshake()
                tlsEnabled = true
                val out = DataOutputStream(sock.getOutputStream())
                val inp = DataInputStream(sock.getInputStream())

                val handshake = JSONObject().apply {
                    put("type", if (pin != null) "pair_request" else "hello")
                    put("deviceId", Build.MODEL)
                    put("deviceName", "${Build.MANUFACTURER} ${Build.MODEL}")
                    if (pin != null) put("pin", pin)
                    if (authToken != null) put("authToken", authToken)
                }
                writeFrame(out, handshake)

                val resp = readFrame(inp) ?: throw IllegalStateException("No pair response")
                if (!resp.optBoolean("accepted", false)) {
                    sock.close()
                    Log.w("NearLink", "Auth rejected by $host (pin=${pin != null})")
                    if (authToken != null) {
                        getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE).edit()
                            .remove(KEY_AUTH_TOKEN)
                            .remove(KEY_PC_NAME)
                            .apply()
                        pairedPcName = null
                    }
                    updateStatus(if (pin != null) "Pairing rejected (wrong PIN)" else "Re-pairing required", false)
                    return@execute
                }

                val pcId = resp.optString("deviceId", host)
                val pcName = resp.optString("deviceName", host)
                val newToken = resp.optString("authToken", "")
                val relayUrl = resp.optString("relayUrl", "")
                val relayRoom = resp.optString("relayRoom", "")
                val relayToken = resp.optString("relayToken", "")
                val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE).edit()
                    .putString(KEY_PC_ID, pcId)
                    .putString(KEY_PC_NAME, pcName)
                    .putString(KEY_LAST_TRANSPORT, if (viaRelay) "relay" else "lan")
                if (!viaRelay) {
                    // Never store the loopback relay address as the LAN host.
                    prefs.putString(KEY_PC_HOST, host)
                }
                if (newToken.isNotEmpty()) {
                    prefs.putString(KEY_AUTH_TOKEN, newToken)
                }
                if (relayUrl.isNotEmpty() && relayRoom.isNotEmpty() && relayToken.isNotEmpty()) {
                    prefs.putString(RelayConfig.KEY_URL, relayUrl)
                        .putString(RelayConfig.KEY_ROOM, relayRoom)
                        .putString(RelayConfig.KEY_TOKEN, relayToken)
                } else if (!viaRelay) {
                    // The PC has no relay (or turned it off): stop trying one.
                    prefs.remove(RelayConfig.KEY_URL)
                        .remove(RelayConfig.KEY_ROOM)
                        .remove(RelayConfig.KEY_TOKEN)
                }
                prefs.apply()
                pairedPcName = pcName

                socket = sock
                outputStream = out
                sock.soTimeout = 15000
                lastRxTimeMs = System.currentTimeMillis()
                isConnecting = false
                // Remember which transport worked so the next reconnect starts there.
                forceRelayNext = viaRelay
                Log.i("NearLink", "Connected to $pcName ($host, relay=$viaRelay)")
                updateStatus(if (viaRelay) "Connected to $pcName (internet)" else "Connected to $pcName", true)
                sendDeviceStatus()
                sendWallpaper()
                NearLinkNotificationListener.emitActiveNotifications()

                while (true) {
                    val msg = readFrame(inp) ?: break
                    lastRxTimeMs = System.currentTimeMillis()
                    if (msg.optString("type") == "file_chunk") {
                        val raw = readRawChunk(inp, msg.optInt("length", 0)) ?: break
                        handleIncoming(msg, raw)
                    } else {
                        handleIncoming(msg, null)
                    }
                }
            } catch (e: Exception) {
                Log.e("NearLink", "Connection error: ${e.message}", e)
                updateStatus("Disconnected: ${e.message}", false)
                // A failed LAN attempt switches the next reconnect to the relay.
                forceRelayNext = !viaRelay && RelayConfig.load(this@NearLinkService) != null
            } finally {
                isConnecting = false
                tunnel?.close()
                if (relayTunnel === tunnel) {
                    relayTunnel = null
                }
                disconnectInternal()
            }
        }
    }

    private fun disconnect() {
        disconnectInternal()
        ioExecutor.execute {
            disconnectInternal()
            updateStatus("Disconnected", false)
        }
    }

    private fun disconnectInternal() {
        outputStream = null
        try {
            socket?.close()
        } catch (_: Exception) {
        }
        socket = null
        val tunnel = relayTunnel
        relayTunnel = null
        try {
            tunnel?.close()
        } catch (_: Exception) {
        }
    }

    private fun enqueueSend(json: JSONObject) {
        val out = outputStream ?: return
        sendExecutor.execute {
            try {
                writeFrame(out, json)
            } catch (_: Exception) {
            }
        }
    }

    private fun handleIncoming(msg: JSONObject, raw: ByteArray? = null) {
        when (msg.optString("type")) {
            "set_mode" -> {
                applyModes(msg.optString("ringerMode", "normal"), msg.optBoolean("dndEnabled", false))
                sendDeviceStatus()
            }
            "notification_reply" -> {
                val id = msg.optString("id")
                val reply = msg.optString("replyText")
                if (id.isNotEmpty() && reply.isNotEmpty()) {
                    NearLinkNotificationListener.reply(id, reply)
                }
            }
            "notification_dismiss" -> {
                val id = msg.optString("id")
                if (id.isNotEmpty()) NearLinkNotificationListener.dismiss(id)
            }
            "media_command" -> handleMediaCommand(msg.optString("action"))
            "set_volume" -> setMediaVolume(msg.optInt("volume", -1))
            "clipboard_sync" -> {
                val text = msg.optString("text", "")
                lastClipboardText = text
                mainHandler.post {
                    val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                    cm.setPrimaryClip(ClipData.newPlainText("NearLink", text))
                }
            }
            "clipboard_watch" -> clipboardWatchEnabled = msg.optBoolean("enabled", true)
            "set_muted_apps" -> {
                val arr = msg.optJSONArray("mutedApps")
                val list = ArrayList<String>()
                if (arr != null) for (i in 0 until arr.length()) list.add(arr.optString(i))
                setMutedApps(this, list)
            }
            "ring_phone" -> ringPhone(
                (msg.optInt("seconds", 0).takeIf { it > 0 }
                    ?: (msg.optLong("durationMs", 12000L) / 1000L).toInt())
            )
            "ping_pc" -> {
                val host = msg.optString("host", "")
                val port = msg.optInt("port", CONTROL_TCP_PORT)
                val latency = pingPc(host, port)
                updateStatus(if (latency != null) "Ping $host: ${latency}ms" else "Ping $host: failed", isConnected)
            }
            // Phase 2: Files & Photos
            "file_transfer" -> saveReceivedFile(msg.optString("fileName"), msg.optString("base64Data"))
            "file_chunk" -> receiveFileChunk(msg, raw)
            "photos_request" -> sendRecentPhotos(msg.optInt("limit", 24))
            "photo_full_request" -> sendFullPhoto(msg.optString("id"))
            "camera_capture" -> captureCameraPhoto()
            // Phase 3: SMS & Calls
            "sms_threads_request" -> sendSmsThreads()
            "sms_send" -> sendSms(msg.optString("address"), msg.optString("body"))
            "call_log_request" -> sendCallLog()
            "call_action" -> handleCallAction(msg.optString("action"), msg.optString("number"))
            "contacts_request" -> sendContacts()
            // Phase 4: Apps & In-App Screen Streaming
            "apps_request" -> sendInstalledApps()
            "screen_stream_start" -> startScreenStream(msg.optString("packageName"))
            "screen_stream_stop" -> stopScreenStream()
            "screen_touch" -> handleScreenTouch(msg)
        }
    }

    private fun startScreenStream(packageName: String) {
        if (packageName.isNotBlank()) {
            try {
                val launch = packageManager.getLaunchIntentForPackage(packageName)
                if (launch != null) {
                    launch.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    startActivity(launch)
                }
            } catch (_: Exception) {
            }
        }
        if (mediaProjection != null && virtualDisplay != null) {
            return
        }
        val intent = Intent(this, ScreenMirrorActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        if (Settings.canDrawOverlays(this)) {
            startActivity(intent)
        } else {
            // Android 10+ blocks background Activity launches without Appear on Top:
            // also post a tap-to-start notification as fallback.
            try {
                startActivity(intent)
            } catch (_: Exception) {
            }
            val pi = PendingIntent.getActivity(
                this, 5002, intent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            val notif = NotificationCompat.Builder(this, CHANNEL_ID)
                .setSmallIcon(android.R.drawable.stat_sys_data_bluetooth)
                .setContentTitle("NearLink Screen Stream")
                .setContentText("Tap to allow screen streaming to your PC")
                .setContentIntent(pi)
                .setAutoCancel(true)
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .build()
            nm.notify(1002, notif)
        }
    }

    private fun beginMediaProjection(resultCode: Int, data: Intent) {
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                startForeground(
                    NOTIF_ID,
                    buildNotification("Streaming screen to PC..."),
                    ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE or ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
                )
            }
            val mgr = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
            val proj = mgr.getMediaProjection(resultCode, data) ?: return
            mediaProjection = proj

            val dm = resources.displayMetrics
            val width = 540
            val height = (width * dm.heightPixels / dm.widthPixels.coerceAtLeast(1)).coerceIn(720, 1440)
            val reader = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 2)
            imageReader = reader

            reader.setOnImageAvailableListener({ r ->
                val img = r.acquireLatestImage() ?: return@setOnImageAvailableListener
                try {
                    val now = System.currentTimeMillis()
                    if (now - lastFrameMs < 65) return@setOnImageAvailableListener
                    lastFrameMs = now
                    val plane = img.planes[0]
                    val buffer = plane.buffer
                    val pixelStride = plane.pixelStride
                    val rowStride = plane.rowStride
                    val rowPadding = rowStride - pixelStride * width
                    val rawBmp = Bitmap.createBitmap(width + rowPadding / pixelStride, height, Bitmap.Config.ARGB_8888)
                    rawBmp.copyPixelsFromBuffer(buffer)
                    val cropped = if (rowPadding > 0) Bitmap.createBitmap(rawBmp, 0, 0, width, height) else rawBmp
                    val baos = ByteArrayOutputStream()
                    cropped.compress(Bitmap.CompressFormat.JPEG, 55, baos)
                    if (cropped !== rawBmp) cropped.recycle()
                    rawBmp.recycle()
                    val b64 = Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
                    enqueueSend(JSONObject().apply {
                        put("type", "screen_frame")
                        put("base64Data", b64)
                    })
                } catch (_: Exception) {
                } finally {
                    img.close()
                }
            }, mainHandler)

            virtualDisplay = proj.createVirtualDisplay(
                "NearLinkMirror",
                width,
                height,
                dm.densityDpi,
                DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                reader.surface,
                null,
                mainHandler
            )
        } catch (_: Exception) {
            stopScreenStream()
        }
    }

    fun captureSingleScreenshot(resultCode: Int, data: Intent) {
        sendExecutor.execute {
            try {
                val mgr = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
                val proj = mgr.getMediaProjection(resultCode, data) ?: return@execute
                val dm = resources.displayMetrics
                val width = 720
                val height = (width * dm.heightPixels / dm.widthPixels.coerceAtLeast(1)).coerceIn(720, 1440)
                val reader = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 1)
                var captured = false
                reader.setOnImageAvailableListener({ r ->
                    if (captured) return@setOnImageAvailableListener
                    val img = r.acquireLatestImage() ?: return@setOnImageAvailableListener
                    captured = true
                    try {
                        val plane = img.planes[0]
                        val buffer = plane.buffer
                        val pixelStride = plane.pixelStride
                        val rowStride = plane.rowStride
                        val rowPadding = rowStride - pixelStride * width
                        val rawBmp = Bitmap.createBitmap(width + rowPadding / pixelStride, height, Bitmap.Config.ARGB_8888)
                        rawBmp.copyPixelsFromBuffer(buffer)
                        val cropped = if (rowPadding > 0) Bitmap.createBitmap(rawBmp, 0, 0, width, height) else rawBmp
                        val baos = ByteArrayOutputStream()
                        cropped.compress(Bitmap.CompressFormat.JPEG, 85, baos)
                        if (cropped !== rawBmp) cropped.recycle()
                        rawBmp.recycle()
                        val b64 = Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
                        mainHandler.post {
                            enqueueSend(JSONObject().apply {
                                put("type", "screenshot_captured")
                                put("base64Data", b64)
                                put("width", width)
                                put("height", height)
                            })
                        }
                    } catch (_: Exception) {
                    } finally {
                        img.close()
                        try { proj.stop() } catch (_: Exception) {}
                        reader.close()
                    }
                }, mainHandler)

                proj.createVirtualDisplay(
                    "NearLinkScreenshot",
                    width,
                    height,
                    dm.densityDpi,
                    DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                    reader.surface,
                    null,
                    mainHandler
                )
            } catch (_: Exception) {
            }
        }
    }

    private fun stopScreenStream() {
        try {
            virtualDisplay?.release()
        } catch (_: Exception) {
        }
        virtualDisplay = null
        try {
            imageReader?.close()
        } catch (_: Exception) {
        }
        imageReader = null
        try {
            mediaProjection?.stop()
        } catch (_: Exception) {
        }
        mediaProjection = null
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            try {
                startForeground(NOTIF_ID, buildNotification(lastStatusText), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
            } catch (_: Exception) {
            }
        }
    }

    private fun handleScreenTouch(msg: JSONObject) {
        val acc = NearLinkAccessibilityService.instance ?: return
        when (msg.optString("action")) {
            "tap" -> acc.performTap(msg.optDouble("x1", 0.5).toFloat(), msg.optDouble("y1", 0.5).toFloat())
            "swipe" -> acc.performSwipe(
                msg.optDouble("x1", 0.5).toFloat(),
                msg.optDouble("y1", 0.5).toFloat(),
                msg.optDouble("x2", 0.5).toFloat(),
                msg.optDouble("y2", 0.5).toFloat(),
                msg.optLong("durationMs", 180L)
            )
            "back", "home", "recents" -> acc.performNav(msg.optString("action"))
        }
    }

    private fun saveReceivedFile(fileName: String, base64Data: String) {
        if (fileName.isBlank() || base64Data.isBlank()) return
        try {
            val bytes = Base64.decode(base64Data, Base64.DEFAULT)
            writeToDownloads(fileName, bytes)
            addTransferRecord(fileName, bytes.size.toLong(), "Receiving", "completed")
        } catch (_: Exception) {
        }
    }

    private fun writeToDownloads(fileName: String, bytes: ByteArray) =
        writeStreamToDownloads(fileName) { out -> out.write(bytes) }

    private fun writeFileToDownloads(fileName: String, sourceFile: File) =
        writeStreamToDownloads(fileName) { out ->
            sourceFile.inputStream().use { inp -> inp.copyTo(out) }
        }

    private fun writeStreamToDownloads(fileName: String, writer: (java.io.OutputStream) -> Unit) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            val values = ContentValues().apply {
                put(MediaStore.Downloads.DISPLAY_NAME, fileName)
                put(MediaStore.Downloads.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/NearLink")
            }
            val uri = contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
            if (uri != null) {
                contentResolver.openOutputStream(uri)?.use(writer)
            }
        } else {
            val dir = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "NearLink")
            dir.mkdirs()
            File(dir, File(fileName).name).outputStream().use(writer)
        }
    }

    /**
     * Streams a file to the PC using raw binary chunks. The JSON frame announces the byte length and
     * the bytes follow immediately, so nothing is base64-inflated and memory stays bounded.
     */
    private fun receiveFileChunk(msg: JSONObject, raw: ByteArray?) {
        if (raw == null) return
        val transferId = msg.optString("transferId")
        val fileName = msg.optString("fileName")
        val seq = msg.optInt("seq", 0)
        val total = msg.optInt("totalChunks", 1)
        if (transferId.isBlank() || fileName.isBlank()) return
        try {
            if (seq == 0) {
                val tmp = File(cacheDir, "nearlink_rx_${transferId.hashCode()}.part")
                if (tmp.exists()) tmp.delete()
                inboundChunks[transferId] = tmp
            }
            val tmp = inboundChunks[transferId] ?: return
            tmp.appendBytes(raw)
            val progress = if (total > 0) ((seq + 1).toFloat() / total).coerceIn(0f, 1f) else 0.5f
            updateTransferProgress(fileName, "Receiving", progress)
            if (seq + 1 >= total) {
                val size = tmp.length()
                writeFileToDownloads(fileName, tmp)
                tmp.delete()
                inboundChunks.remove(transferId)
                addTransferRecord(fileName, size, "Received", "Done")
                mainHandler.postDelayed({ clearTransferProgress() }, 1000)
            }
        } catch (_: Exception) {
            inboundChunks.remove(transferId)?.delete()
        }
    }

    private fun sendFileUri(uri: Uri) {
        sendExecutor.execute {
            var name = "file.bin"
            var totalSize = -1L
            try {
                contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                    if (c.moveToFirst()) {
                        name = c.getString(0) ?: name
                        if (!c.isNull(1)) totalSize = c.getLong(1)
                    }
                }
                updateTransferProgress(name, "Sending", 0.05f)
                val input = contentResolver.openInputStream(uri) ?: return@execute
                val transferId = "${System.currentTimeMillis()}-${name.hashCode()}"
                val totalChunks = if (totalSize > 0) ((totalSize + CHUNK_SIZE - 1) / CHUNK_SIZE).toInt() else 0
                val out = outputStream ?: return@execute
                input.use {
                    val buf = ByteArray(CHUNK_SIZE)
                    var seq = 0
                    var readTotal = 0L
                    while (true) {
                        val n = it.read(buf)
                        if (n <= 0) break
                        writeChunkFrame(out, transferId, name, seq, totalChunks, buf, n)
                        readTotal += n
                        seq++
                        val estimatedTotal = if (totalChunks > 0) totalChunks else seq + 1
                        updateTransferProgress(name, "Sending", (seq.toFloat() / estimatedTotal * 0.95f).coerceIn(0.05f, 0.95f))
                    }
                }
                updateTransferProgress(name, "Sending", 1.0f)
                addTransferRecord(name, totalSize.coerceAtLeast(0), "Sending", "completed")
                mainHandler.postDelayed({ clearTransferProgress() }, 1200)
            } catch (_: Exception) {
                addTransferRecord(name, 0, "Sending", "failed")
                clearTransferProgress()
            }
        }
    }

    fun sendFileByPath(path: String) {
        sendExecutor.execute {
            try {
                val file = File(path)
                val name = file.name
                val totalSize = file.length()
                updateTransferProgress(name, "Sending", 0.05f)
                val transferId = "${System.currentTimeMillis()}-${name.hashCode()}"
                val totalChunks = ((totalSize + CHUNK_SIZE - 1) / CHUNK_SIZE).toInt()
                val out = outputStream ?: return@execute
                file.inputStream().use { input ->
                    val buf = ByteArray(CHUNK_SIZE)
                    var seq = 0
                    while (true) {
                        val n = input.read(buf)
                        if (n <= 0) break
                        writeChunkFrame(out, transferId, name, seq, totalChunks, buf, n)
                        seq++
                        val estimatedTotal = if (totalChunks > 0) totalChunks else seq + 1
                        updateTransferProgress(name, "Sending", (seq.toFloat() / estimatedTotal * 0.95f).coerceIn(0.05f, 0.95f))
                    }
                }
                updateTransferProgress(name, "Sending", 1.0f)
                addTransferRecord(name, totalSize, "Sending", "completed", path)
                mainHandler.postDelayed({ clearTransferProgress() }, 1200)
            } catch (_: Exception) {
                clearTransferProgress()
            }
        }
    }

    private fun writeChunkFrame(
        out: DataOutputStream,
        transferId: String,
        fileName: String,
        seq: Int,
        totalChunks: Int,
        data: ByteArray,
        length: Int
    ) {
        val meta = JSONObject().apply {
            put("type", "file_chunk")
            put("transferId", transferId)
            put("fileName", fileName)
            put("seq", seq)
            put("totalChunks", totalChunks)
            put("length", length)
        }
        writeFrame(out, meta)
        out.write(data, 0, length)
        out.flush()
    }

    private fun updateTransferProgress(name: String, direction: String, progress: Float) {
        transferFileName = name
        transferDirection = direction
        transferProgress = progress.coerceIn(0f, 1f)
        mainHandler.post { onStateChanged?.invoke() }
    }

    private fun clearTransferProgress() {
        transferFileName = null
        transferDirection = null
        transferProgress = 0f
        mainHandler.post { onStateChanged?.invoke() }
    }

    private fun sendRecentPhotos(limit: Int) {
        sendExecutor.execute {
            val arr = JSONArray()
            try {
                val proj = arrayOf(
                    MediaStore.Images.Media._ID,
                    MediaStore.Images.Media.DISPLAY_NAME,
                    MediaStore.Images.Media.DATE_ADDED
                )
                contentResolver.query(
                    MediaStore.Images.Media.EXTERNAL_CONTENT_URI,
                    proj,
                    null,
                    null,
                    "${MediaStore.Images.Media.DATE_ADDED} DESC"
                )?.use { cursor ->
                    var count = 0
                    while (cursor.moveToNext() && count < limit) {
                        val id = cursor.getLong(0)
                        val name = cursor.getString(1) ?: "photo_$id.jpg"
                        val ts = cursor.getLong(2) * 1000L
                        val uri = ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, id)
                        val thumbB64 = try {
                            val bmp = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                                contentResolver.loadThumbnail(uri, Size(240, 240), null)
                            } else {
                                MediaStore.Images.Thumbnails.getThumbnail(
                                    contentResolver, id, MediaStore.Images.Thumbnails.MINI_KIND, null
                                )
                            }
                            if (bmp != null) {
                                val baos = ByteArrayOutputStream()
                                bmp.compress(Bitmap.CompressFormat.JPEG, 75, baos)
                                Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
                            } else ""
                        } catch (_: Exception) {
                            ""
                        }
                        arr.put(JSONObject().apply {
                            put("id", id.toString())
                            put("name", name)
                            put("timestamp", ts)
                            put("thumbnailBase64", thumbB64)
                        })
                        count++
                    }
                }
            } catch (_: Exception) {
            }
            enqueueSend(JSONObject().apply {
                put("type", "photos_response")
                put("photos", arr)
            })
        }
    }

    private fun sendFullPhoto(idStr: String) {
        sendExecutor.execute {
            try {
                val id = idStr.toLongOrNull() ?: return@execute
                val uri = ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, id)
                var name = "photo_$id.jpg"
                contentResolver.query(uri, arrayOf(MediaStore.Images.Media.DISPLAY_NAME), null, null, null)?.use { c ->
                    if (c.moveToFirst()) name = c.getString(0) ?: name
                }
                val bytes = contentResolver.openInputStream(uri)?.use { it.readBytes() } ?: return@execute
                val out = outputStream ?: return@execute
                writeFrame(out, JSONObject().apply {
                    put("type", "photo_full_response")
                    put("id", idStr)
                    put("fileName", name)
                    put("base64Data", Base64.encodeToString(bytes, Base64.NO_WRAP))
                })
            } catch (_: Exception) {
            }
        }
    }

    private fun sendSmsThreads() {
        sendExecutor.execute {
            val arr = JSONArray()
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.READ_SMS) == PackageManager.PERMISSION_GRANTED) {
                try {
                    contentResolver.query(
                        Telephony.Sms.CONTENT_URI,
                        arrayOf(Telephony.Sms.ADDRESS, Telephony.Sms.BODY, Telephony.Sms.DATE, Telephony.Sms.TYPE),
                        null,
                        null,
                        "${Telephony.Sms.DATE} DESC"
                    )?.use { c ->
                        var count = 0
                        while (c.moveToNext() && count < 30) {
                            arr.put(JSONObject().apply {
                                put("address", c.getString(0) ?: "Unknown")
                                put("body", c.getString(1) ?: "")
                                put("timestamp", c.getLong(2))
                                put("isIncoming", c.getInt(3) == Telephony.Sms.MESSAGE_TYPE_INBOX)
                            })
                            count++
                        }
                    }
                } catch (_: Exception) {
                }
            }
            enqueueSend(JSONObject().apply {
                put("type", "sms_threads_response")
                put("threads", arr)
            })
        }
    }

    @Suppress("DEPRECATION")
    private fun sendSms(address: String, body: String) {
        if (address.isBlank() || body.isBlank()) return
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.SEND_SMS) != PackageManager.PERMISSION_GRANTED) return
        try {
            val sms = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                getSystemService(SmsManager::class.java)
            } else {
                SmsManager.getDefault()
            }
            sms.sendTextMessage(address, null, body, null, null)
        } catch (_: Exception) {
        }
    }

    private fun sendContacts() {
        sendExecutor.execute {
            val arr = JSONArray()
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.READ_CONTACTS) == PackageManager.PERMISSION_GRANTED) {
                try {
                    val proj = arrayOf(
                        ContactsContract.CommonDataKinds.Phone.CONTACT_ID,
                        ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME,
                        ContactsContract.CommonDataKinds.Phone.NUMBER
                    )
                    contentResolver.query(
                        ContactsContract.CommonDataKinds.Phone.CONTENT_URI,
                        proj,
                        null,
                        null,
                        "${ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME} ASC"
                    )?.use { c ->
                        val seen = HashSet<String>()
                        var count = 0
                        while (c.moveToNext() && count < 500) {
                            val id = c.getString(0) ?: continue
                            val name = c.getString(1) ?: ""
                            val number = c.getString(2) ?: ""
                            if (number.isBlank()) continue
                            val key = "$id|$number"
                            if (!seen.add(key)) continue
                            arr.put(JSONObject().apply {
                                put("id", id)
                                put("name", name)
                                put("number", number.replace(" ", ""))
                            })
                            count++
                        }
                    }
                } catch (_: Exception) {
                }
            }
            enqueueSend(JSONObject().apply {
                put("type", "contacts_response")
                put("contacts", arr)
            })
        }
    }

    private fun ringPhone(seconds: Int) {
        mainHandler.post {
            try {
                stopRingtone()
                val am = getSystemService(Context.AUDIO_SERVICE) as AudioManager
                val previous = am.getStreamVolume(AudioManager.STREAM_ALARM)
                am.setStreamVolume(AudioManager.STREAM_ALARM, am.getStreamMaxVolume(AudioManager.STREAM_ALARM), 0)
                val uri = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_ALARM)
                    ?: RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE)
                val tone = RingtoneManager.getRingtone(this, uri)
                tone.audioAttributes = android.media.AudioAttributes.Builder()
                    .setUsage(android.media.AudioAttributes.USAGE_ALARM)
                    .setContentType(android.media.AudioAttributes.CONTENT_TYPE_SONIFICATION)
                    .build()
                tone.play()
                ringtone = tone
                mainHandler.postDelayed({
                    stopRingtone()
                    runCatching { am.setStreamVolume(AudioManager.STREAM_ALARM, previous, 0) }
                }, (seconds.coerceIn(1, 60)) * 1000L)
            } catch (_: Exception) {
            }
        }
    }

    private fun stopRingtone() {
        try {
            ringtone?.stop()
        } catch (_: Exception) {
        }
        ringtone = null
    }

    private fun setMediaVolume(volume: Int) {
        if (volume < 0) return
        try {
            val am = getSystemService(Context.AUDIO_SERVICE) as AudioManager
            val max = am.getStreamMaxVolume(AudioManager.STREAM_MUSIC)
            val target = (volume.coerceIn(0, 100) * max / 100)
            am.setStreamVolume(AudioManager.STREAM_MUSIC, target, AudioManager.FLAG_SHOW_UI)
            sendDeviceStatus()
        } catch (_: Exception) {
        }
    }

    @Suppress("DEPRECATION")
    private fun captureCameraPhoto() {
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) return
        releaseCamera()
        try {
            val cam = Camera.open(0)
            camera = cam
            val texture = SurfaceTexture(0)
            cam.setPreviewTexture(texture)
            cam.startPreview()
            cam.takePicture(null, null) { data, _ ->
                try {
                    if (data != null && data.isNotEmpty()) {
                        val b64 = Base64.encodeToString(data, Base64.NO_WRAP)
                        enqueueSend(JSONObject().apply {
                            put("type", "camera_response")
                            put("fileName", "camera_${System.currentTimeMillis()}.jpg")
                            put("base64Data", b64)
                        })
                    }
                } catch (_: Exception) {
                } finally {
                    releaseCamera()
                }
            }
        } catch (_: Exception) {
            releaseCamera()
        }
    }

    private fun releaseCamera() {
        try {
            camera?.stopPreview()
        } catch (_: Exception) {
        }
        try {
            camera?.release()
        } catch (_: Exception) {
        }
        camera = null
    }

    private fun startClipboardWatcher() {
        try {
            val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            val listener = ClipboardManager.OnPrimaryClipChangedListener {
                if (!clipboardWatchEnabled || !isConnected) return@OnPrimaryClipChangedListener
                try {
                    val text = cm.primaryClip?.getItemAt(0)?.coerceToText(this)?.toString() ?: return@OnPrimaryClipChangedListener
                    if (text.isBlank() || text == lastClipboardText) return@OnPrimaryClipChangedListener
                    lastClipboardText = text
                    enqueueSend(JSONObject().apply {
                        put("type", "clipboard_sync")
                        put("text", text)
                    })
                } catch (_: Exception) {
                }
            }
            clipboardListener = listener
            cm.addPrimaryClipChangedListener(listener)
        } catch (_: Exception) {
        }
    }

    private fun stopClipboardWatcher() {
        try {
            val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            clipboardListener?.let { cm.removePrimaryClipChangedListener(it) }
        } catch (_: Exception) {
        }
        clipboardListener = null
    }

    private fun sendCallLog() {
        sendExecutor.execute {
            val arr = JSONArray()
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.READ_CALL_LOG) == PackageManager.PERMISSION_GRANTED) {
                try {
                    contentResolver.query(
                        CallLog.Calls.CONTENT_URI,
                        arrayOf(
                            CallLog.Calls.NUMBER,
                            CallLog.Calls.CACHED_NAME,
                            CallLog.Calls.TYPE,
                            CallLog.Calls.DATE
                        ),
                        null,
                        null,
                        "${CallLog.Calls.DATE} DESC"
                    )?.use { c ->
                        var count = 0
                        while (c.moveToNext() && count < 30) {
                            val typeStr = when (c.getInt(2)) {
                                CallLog.Calls.INCOMING_TYPE -> "Incoming"
                                CallLog.Calls.OUTGOING_TYPE -> "Outgoing"
                                CallLog.Calls.MISSED_TYPE -> "Missed"
                                CallLog.Calls.REJECTED_TYPE -> "Declined"
                                else -> "Call"
                            }
                            val rawNumber = c.getString(0).orEmpty()
                            val cachedName = c.getString(1).orEmpty()
                            val resolvedName = if (cachedName.isNotBlank()) cachedName else if (rawNumber.isNotBlank()) lookupContactName(rawNumber) else ""
                            arr.put(JSONObject().apply {
                                put("number", if (rawNumber.isNotBlank()) rawNumber else "Unknown")
                                put("callerName", resolvedName)
                                put("state", typeStr)
                                put("timestamp", c.getLong(3))
                            })
                            count++
                        }
                    }
                } catch (_: Exception) {
                }
            }
            enqueueSend(JSONObject().apply {
                put("type", "call_log_response")
                put("calls", arr)
            })
        }
    }

    @Suppress("DEPRECATION")
    private fun handleCallAction(action: String, number: String) {
        when (action) {
            "dial" -> {
                if (number.isNotBlank() &&
                    ContextCompat.checkSelfPermission(this, Manifest.permission.CALL_PHONE) == PackageManager.PERMISSION_GRANTED
                ) {
                    val intent = Intent(Intent.ACTION_CALL, Uri.parse("tel:$number")).apply {
                        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                    }
                    startActivity(intent)
                }
            }
            "answer" -> {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O &&
                    ContextCompat.checkSelfPermission(this, Manifest.permission.ANSWER_PHONE_CALLS) == PackageManager.PERMISSION_GRANTED
                ) {
                    val tm = getSystemService(Context.TELECOM_SERVICE) as TelecomManager
                    tm.acceptRingingCall()
                }
            }
            "end" -> {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P &&
                    ContextCompat.checkSelfPermission(this, Manifest.permission.ANSWER_PHONE_CALLS) == PackageManager.PERMISSION_GRANTED
                ) {
                    val tm = getSystemService(Context.TELECOM_SERVICE) as TelecomManager
                    tm.endCall()
                }
            }
        }
    }

    @Suppress("DEPRECATION")
    private fun registerCallStateListener() {
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.READ_PHONE_STATE) != PackageManager.PERMISSION_GRANTED) {
            return
        }
        val tm = getSystemService(Context.TELEPHONY_SERVICE) as TelephonyManager
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            val cb = object : TelephonyCallback(), TelephonyCallback.CallStateListener {
                override fun onCallStateChanged(state: Int) {
                    emitCallState(state, "")
                }
            }
            tm.registerTelephonyCallback(mainExecutor, cb)
            telephonyCallback = cb
        } else {
            val listener = object : PhoneStateListener() {
                override fun onCallStateChanged(state: Int, phoneNumber: String?) {
                    emitCallState(state, phoneNumber.orEmpty())
                }
            }
            tm.listen(listener, PhoneStateListener.LISTEN_CALL_STATE)
            telephonyCallback = listener
        }
    }

    @Suppress("DEPRECATION")
    private fun unregisterCallStateListener() {
        val cb = telephonyCallback ?: return
        val tm = getSystemService(Context.TELEPHONY_SERVICE) as TelephonyManager
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && cb is TelephonyCallback) {
            tm.unregisterTelephonyCallback(cb)
        } else if (cb is PhoneStateListener) {
            tm.listen(cb, PhoneStateListener.LISTEN_NONE)
        }
        telephonyCallback = null
    }

    private fun registerBatteryReceiver() {
        batteryReceiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context, intent: Intent) {
                if (intent.action == Intent.ACTION_BATTERY_CHANGED) {
                    sendDeviceStatus()
                }
            }
        }
        val filter = IntentFilter(Intent.ACTION_BATTERY_CHANGED)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            registerReceiver(batteryReceiver, filter, Context.RECEIVER_NOT_EXPORTED)
        } else {
            registerReceiver(batteryReceiver, filter)
        }
    }

    private fun unregisterBatteryReceiver() {
        batteryReceiver?.let {
            try {
                unregisterReceiver(it)
            } catch (_: Exception) {
            }
        }
        batteryReceiver = null
    }

    private fun emitCallState(state: Int, number: String) {
        val stateName = when (state) {
            TelephonyManager.CALL_STATE_RINGING -> "ringing"
            TelephonyManager.CALL_STATE_OFFHOOK -> "offhook"
            else -> "idle"
        }
        val callerName = if (number.isNotBlank()) lookupContactName(number) else ""
        enqueueSend(JSONObject().apply {
            put("type", "call_event")
            put("state", stateName)
            put("number", number)
            put("callerName", callerName)
            put("timestamp", System.currentTimeMillis())
        })
        if (state == TelephonyManager.CALL_STATE_IDLE) {
            mainHandler.postDelayed({ sendCallLog() }, 800)
        }
    }

    private fun lookupContactName(number: String): String {
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.READ_CONTACTS) != PackageManager.PERMISSION_GRANTED) return ""
        return try {
            val uri = Uri.withAppendedPath(
                ContactsContract.PhoneLookup.CONTENT_FILTER_URI,
                Uri.encode(number)
            )
            contentResolver.query(uri, arrayOf(ContactsContract.PhoneLookup.DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst()) c.getString(0) ?: "" else ""
            } ?: ""
        } catch (_: Exception) {
            ""
        }
    }

    private fun sendInstalledApps() {
        sendExecutor.execute {
            val arr = JSONArray()
            try {
                val intent = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)
                val resolved = packageManager.queryIntentActivities(intent, 0)
                val seen = HashSet<String>()
                for (ri in resolved) {
                    val pkg = ri.activityInfo.packageName
                    if (seen.add(pkg)) {
                        val iconB64 = try {
                            val d = ri.loadIcon(packageManager)
                            val size = 96
                            val bmp = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
                            val c = android.graphics.Canvas(bmp)
                            d.setBounds(0, 0, size, size)
                            d.draw(c)
                            val baos = ByteArrayOutputStream()
                            bmp.compress(Bitmap.CompressFormat.PNG, 100, baos)
                            Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
                        } catch (_: Exception) {
                            ""
                        }
                        arr.put(JSONObject().apply {
                            put("packageName", pkg)
                            put("label", ri.loadLabel(packageManager).toString())
                            if (iconB64.isNotEmpty()) put("iconBase64", iconB64)
                        })
                    }
                }
            } catch (_: Exception) {
            }
            enqueueSend(JSONObject().apply {
                put("type", "apps_response")
                put("apps", arr)
            })
        }
    }

    private fun applyModes(ringerMode: String, dndEnabled: Boolean) {
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        if (nm.isNotificationPolicyAccessGranted) {
            nm.setInterruptionFilter(
                if (dndEnabled) NotificationManager.INTERRUPTION_FILTER_PRIORITY
                else NotificationManager.INTERRUPTION_FILTER_ALL
            )
        }

        val am = getSystemService(Context.AUDIO_SERVICE) as AudioManager
        val target = when (ringerMode) {
            "silent" -> AudioManager.RINGER_MODE_SILENT
            "vibrate" -> AudioManager.RINGER_MODE_VIBRATE
            else -> AudioManager.RINGER_MODE_NORMAL
        }
        try {
            am.ringerMode = target
        } catch (_: SecurityException) {
        }
    }

    private fun handleMediaCommand(action: String) {
        val am = getSystemService(Context.AUDIO_SERVICE) as AudioManager
        when (action) {
            "play_pause" -> dispatchMediaKey(am, KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE)
            "next" -> dispatchMediaKey(am, KeyEvent.KEYCODE_MEDIA_NEXT)
            "prev" -> dispatchMediaKey(am, KeyEvent.KEYCODE_MEDIA_PREVIOUS)
            "vol_up" -> am.adjustVolume(AudioManager.ADJUST_RAISE, AudioManager.FLAG_SHOW_UI)
            "vol_down" -> am.adjustVolume(AudioManager.ADJUST_LOWER, AudioManager.FLAG_SHOW_UI)
        }
    }

    private fun dispatchMediaKey(am: AudioManager, keyCode: Int) {
        am.dispatchMediaKeyEvent(KeyEvent(KeyEvent.ACTION_DOWN, keyCode))
        am.dispatchMediaKeyEvent(KeyEvent(KeyEvent.ACTION_UP, keyCode))
    }

    private fun sendWallpaper() {
        sendExecutor.execute {
            try {
                val wm = WallpaperManager.getInstance(this)
                val drawable = wm.drawable ?: return@execute
                val w = drawable.intrinsicWidth.coerceAtLeast(1)
                val h = drawable.intrinsicHeight.coerceAtLeast(1)
                val targetW = 320
                val targetH = (targetW * h / w).coerceIn(180, 720)
                val bmp = Bitmap.createBitmap(targetW, targetH, Bitmap.Config.ARGB_8888)
                val canvas = android.graphics.Canvas(bmp)
                drawable.setBounds(0, 0, targetW, targetH)
                drawable.draw(canvas)
                val baos = ByteArrayOutputStream()
                bmp.compress(Bitmap.CompressFormat.JPEG, 70, baos)
                val b64 = Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
                enqueueSend(JSONObject().apply {
                    put("type", "device_wallpaper")
                    put("base64Data", b64)
                })
            } catch (_: SecurityException) {
            } catch (_: Exception) {
            }
        }
    }

    private fun sendDeviceStatus() {
        val bm = getSystemService(Context.BATTERY_SERVICE) as BatteryManager
        val battery = bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY)
        val charging = bm.isCharging

        val am = getSystemService(Context.AUDIO_SERVICE) as AudioManager
        val ringer = when (am.ringerMode) {
            AudioManager.RINGER_MODE_SILENT -> "silent"
            AudioManager.RINGER_MODE_VIBRATE -> "vibrate"
            else -> "normal"
        }

        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        val dnd = nm.currentInterruptionFilter != NotificationManager.INTERRUPTION_FILTER_ALL

        val maxVol = am.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
        val volPercent = am.getStreamVolume(AudioManager.STREAM_MUSIC) * 100 / maxVol

        enqueueSend(JSONObject().apply {
            put("type", "device_status")
            put("batteryPercent", battery)
            put("isCharging", charging)
            put("ringerMode", ringer)
            put("dndEnabled", dnd)
            put("volume", volPercent)
        })
    }

    private fun sendCurrentClipboard() {
        mainHandler.post {
            val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            val text = cm.primaryClip?.getItemAt(0)?.coerceToText(this)?.toString() ?: return@post
            enqueueSend(JSONObject().apply {
                put("type", "clipboard_sync")
                put("text", text)
            })
        }
    }

    private fun writeFrame(out: DataOutputStream, json: JSONObject) {
        val bytes = json.toString().toByteArray(Charsets.UTF_8)
        val header = ByteBuffer.allocate(4).order(ByteOrder.BIG_ENDIAN).putInt(bytes.size).array()
        out.write(header)
        out.write(bytes)
        out.flush()
    }

    private fun readFrame(inp: DataInputStream): JSONObject? {
        val header = ByteArray(4)
        try {
            inp.readFully(header)
        } catch (_: Exception) {
            return null
        }
        val length = ByteBuffer.wrap(header).order(ByteOrder.BIG_ENDIAN).int
        if (length <= 0 || length > 64 * 1024 * 1024) return null
        val payload = ByteArray(length)
        var offset = 0
        val showProgress = length > 128 * 1024
        if (showProgress) {
            updateTransferProgress("Incoming transfer", "Receiving", 0f)
        }
        while (offset < length) {
            val chunk = minOf(65536, length - offset)
            inp.readFully(payload, offset, chunk)
            offset += chunk
            if (showProgress) {
                updateTransferProgress("Incoming transfer", "Receiving", offset.toFloat() / length)
            }
        }
        if (showProgress) {
            mainHandler.postDelayed({ clearTransferProgress() }, 1000)
        }
        return JSONObject(String(payload, Charsets.UTF_8))
    }

    private fun readRawChunk(inp: DataInputStream, length: Int): ByteArray? {
        if (length <= 0 || length > 8 * 1024 * 1024) return null
        return try {
            val data = ByteArray(length)
            inp.readFully(data)
            data
        } catch (_: Exception) {
            null
        }
    }

    private fun updateStatus(text: String, connected: Boolean) {
        isConnected = connected
        lastStatusText = text
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        nm.notify(NOTIF_ID, buildNotification(text))
        mainHandler.post { onStateChanged?.invoke() }
    }

    private fun createNotificationChannel() {
        val channel = NotificationChannel(
            CHANNEL_ID,
            "NearLink Connection",
            NotificationManager.IMPORTANCE_LOW
        )
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        nm.createNotificationChannel(channel)
    }

    private fun buildNotification(text: String) =
        NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.stat_sys_data_bluetooth)
            .setContentTitle("NearLink")
            .setContentText(text)
            .setOngoing(true)
            .build()
}
