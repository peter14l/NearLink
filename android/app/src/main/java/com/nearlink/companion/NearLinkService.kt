package com.nearlink.companion

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.app.WallpaperManager
import android.content.ClipData
import android.content.ClipboardManager
import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.PixelFormat
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.AudioManager
import android.media.ImageReader
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.net.Uri
import android.os.BatteryManager
import android.os.Build
import android.os.Environment
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.provider.CallLog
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
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

class NearLinkService : Service() {

    companion object {
        const val ACTION_CONNECT = "com.nearlink.CONNECT"
        const val ACTION_DISCONNECT = "com.nearlink.DISCONNECT"
        const val ACTION_FORGET = "com.nearlink.FORGET"
        const val ACTION_SEND_CLIPBOARD = "com.nearlink.SEND_CLIPBOARD"
        const val ACTION_SEND_FILE = "com.nearlink.SEND_FILE"
        const val ACTION_START_PROJECTION = "com.nearlink.START_PROJECTION"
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

        private const val CHANNEL_ID = "nearlink_service"
        private const val NOTIF_ID = 1001
        private const val DISCOVERY_UDP_PORT = 49152
        private const val CONTROL_TCP_PORT = 49153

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
        private var instance: NearLinkService? = null

        var onStateChanged: (() -> Unit)? = null

        fun sendIfConnected(json: JSONObject) {
            instance?.enqueueSend(json)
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
    private var lastFrameMs: Long = 0L

    override fun onCreate() {
        super.onCreate()
        instance = this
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
        if (!savedHost.isNullOrBlank() && !savedToken.isNullOrBlank()) {
            connectWithToken(savedHost, savedToken)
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
                    if (savedHost.isNotEmpty() && !savedToken.isNullOrBlank()) {
                        connectWithToken(savedHost, savedToken)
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
        }
        return START_STICKY
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onDestroy() {
        discoveryRunning.set(false)
        reconnectRunning.set(false)
        stopScreenStream()
        unregisterCallStateListener()
        disconnect()
        ioExecutor.shutdownNow()
        sendExecutor.shutdownNow()
        instance = null
        super.onDestroy()
    }

    private fun startAutoReconnectLoop() {
        if (!reconnectRunning.compareAndSet(false, true)) return
        Thread {
            while (reconnectRunning.get()) {
                try {
                    Thread.sleep(3000)
                    if (!isConnected) {
                        val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                        val savedHost = prefs.getString(KEY_PC_HOST, null)
                        val savedToken = prefs.getString(KEY_AUTH_TOKEN, null)
                        if (!savedHost.isNullOrBlank() && !savedToken.isNullOrBlank()) {
                            connectWithToken(savedHost, savedToken)
                        }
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
                            if (json.optString("type") == "discover" && json.optString("platform") == "windows") {
                                val pcIp = packet.address.hostAddress
                                val pcId = json.optString("deviceId", "")
                                discoveredHost = pcIp
                                val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
                                val savedId = prefs.getString(KEY_PC_ID, null)
                                val savedToken = prefs.getString(KEY_AUTH_TOKEN, null)
                                if (!isConnected && pcIp != null && savedId == pcId && !savedToken.isNullOrBlank()) {
                                    prefs.edit().putString(KEY_PC_HOST, pcIp).apply()
                                    connectWithToken(pcIp, savedToken)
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
    private fun connectWithToken(host: String, authToken: String) = connectInternal(host, pin = null, authToken = authToken)

    private fun forgetPairedPc() {
        getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE).edit().clear().apply()
        pairedPcName = null
        disconnectInternal()
        disconnect()
    }

    private fun connectInternal(host: String, pin: String?, authToken: String?) {
        disconnectInternal()
        ioExecutor.execute {
            disconnectInternal()
            Log.i("NearLink", "Connecting to $host (pin=${pin != null}, token=${authToken != null})")
            updateStatus("Connecting to $host...", false)
            try {
                val sock = Socket()
                sock.connect(InetSocketAddress(host, CONTROL_TCP_PORT), 5000)
                sock.tcpNoDelay = true
                sock.soTimeout = 15000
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
                val prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE).edit()
                    .putString(KEY_PC_ID, pcId)
                    .putString(KEY_PC_NAME, pcName)
                    .putString(KEY_PC_HOST, host)
                if (newToken.isNotEmpty()) {
                    prefs.putString(KEY_AUTH_TOKEN, newToken)
                }
                prefs.apply()
                pairedPcName = pcName

                socket = sock
                outputStream = out
                Log.i("NearLink", "Connected to $pcName ($host)")
                updateStatus("Connected to $pcName", true)
                sendDeviceStatus()
                sendWallpaper()

                while (true) {
                    val msg = readFrame(inp) ?: break
                    handleIncoming(msg)
                }
            } catch (e: Exception) {
                Log.e("NearLink", "Connection error: ${e.message}", e)
                updateStatus("Disconnected: ${e.message}", false)
            } finally {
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

    private fun handleIncoming(msg: JSONObject) {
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
            "clipboard_sync" -> {
                val text = msg.optString("text", "")
                mainHandler.post {
                    val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                    cm.setPrimaryClip(ClipData.newPlainText("NearLink", text))
                }
            }
            // Phase 2: Files & Photos
            "file_transfer" -> saveReceivedFile(msg.optString("fileName"), msg.optString("base64Data"))
            "photos_request" -> sendRecentPhotos(msg.optInt("limit", 24))
            "photo_full_request" -> sendFullPhoto(msg.optString("id"))
            // Phase 3: SMS & Calls
            "sms_threads_request" -> sendSmsThreads()
            "sms_send" -> sendSms(msg.optString("address"), msg.optString("body"))
            "call_log_request" -> sendCallLog()
            "call_action" -> handleCallAction(msg.optString("action"), msg.optString("number"))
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
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val values = ContentValues().apply {
                    put(MediaStore.Downloads.DISPLAY_NAME, fileName)
                    put(MediaStore.Downloads.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/NearLink")
                }
                val uri = contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
                if (uri != null) {
                    contentResolver.openOutputStream(uri)?.use { it.write(bytes) }
                }
            } else {
                val dir = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "NearLink")
                dir.mkdirs()
                File(dir, File(fileName).name).writeBytes(bytes)
            }
        } catch (_: Exception) {
        }
    }

    private fun sendFileUri(uri: Uri) {
        sendExecutor.execute {
            try {
                var name = "file.bin"
                var totalSize = -1L
                contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                    if (c.moveToFirst()) {
                        name = c.getString(0) ?: name
                        if (!c.isNull(1)) totalSize = c.getLong(1)
                    }
                }
                updateTransferProgress(name, "Sending", 0.05f)
                val input = contentResolver.openInputStream(uri) ?: return@execute
                val baos = ByteArrayOutputStream()
                val buf = ByteArray(65536)
                var readTotal = 0L
                input.use {
                    while (true) {
                        val n = it.read(buf)
                        if (n <= 0) break
                        baos.write(buf, 0, n)
                        readTotal += n
                        if (totalSize > 0) {
                            updateTransferProgress(name, "Sending", (readTotal.toFloat() / totalSize * 0.7f).coerceIn(0.05f, 0.7f))
                        }
                    }
                }
                val bytes = baos.toByteArray()
                updateTransferProgress(name, "Sending", 0.85f)
                val b64 = Base64.encodeToString(bytes, Base64.NO_WRAP)
                val out = outputStream ?: return@execute
                writeFrame(out, JSONObject().apply {
                    put("type", "file_transfer")
                    put("fileName", name)
                    put("base64Data", b64)
                })
                updateTransferProgress(name, "Sending", 1.0f)
                mainHandler.postDelayed({ clearTransferProgress() }, 1200)
            } catch (_: Exception) {
                clearTransferProgress()
            }
        }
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
                            arr.put(JSONObject().apply {
                                put("number", c.getString(0) ?: "Unknown")
                                put("callerName", c.getString(1) ?: "")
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

    private fun emitCallState(state: Int, number: String) {
        val stateName = when (state) {
            TelephonyManager.CALL_STATE_RINGING -> "ringing"
            TelephonyManager.CALL_STATE_OFFHOOK -> "offhook"
            else -> "idle"
        }
        enqueueSend(JSONObject().apply {
            put("type", "call_event")
            put("state", stateName)
            put("number", number)
        })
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
                            val bmp = Bitmap.createBitmap(48, 48, Bitmap.Config.ARGB_8888)
                            val c = android.graphics.Canvas(bmp)
                            d.setBounds(0, 0, 48, 48)
                            d.draw(c)
                            val baos = ByteArrayOutputStream()
                            bmp.compress(Bitmap.CompressFormat.PNG, 85, baos)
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

        enqueueSend(JSONObject().apply {
            put("type", "device_status")
            put("batteryPercent", battery)
            put("isCharging", charging)
            put("ringerMode", ringer)
            put("dndEnabled", dnd)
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
