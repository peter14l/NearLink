package com.nearlink.companion

import android.Manifest
import android.app.NotificationManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBarsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat

private val NearLinkDarkScheme = darkColorScheme(
    primary = Color(0xFF4F8CFF),
    onPrimary = Color.White,
    background = Color(0xFF0E1116),
    surface = Color(0xFF161A22),
    surfaceVariant = Color(0xFF1E2430),
    onBackground = Color(0xFFF3F4F6),
    onSurface = Color(0xFFF3F4F6),
    onSurfaceVariant = Color(0xFF9CA3AF),
    outline = Color(0xFF2D3545),
)

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        ContextCompat.startForegroundService(this, Intent(this, NearLinkService::class.java))
        handleShareIntent(intent)
        setContent {
            MaterialTheme(colorScheme = NearLinkDarkScheme) {
                Surface(
                    modifier = Modifier.fillMaxSize(),
                    color = MaterialTheme.colorScheme.background
                ) {
                    NearLinkScreen()
                }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleShareIntent(intent)
    }

    @Suppress("DEPRECATION")
    private fun handleShareIntent(intent: Intent?) {
        when (intent?.action) {
            Intent.ACTION_SEND -> {
                val uri = intent.getParcelableExtra<Uri>(Intent.EXTRA_STREAM)
                if (uri != null) {
                    startService(Intent(this, NearLinkService::class.java).apply {
                        action = NearLinkService.ACTION_SEND_FILE
                        putExtra(NearLinkService.EXTRA_FILE_URI, uri.toString())
                    })
                } else {
                    val text = intent.getStringExtra(Intent.EXTRA_TEXT)
                    if (!text.isNullOrBlank()) {
                        NearLinkService.sendIfConnected(org.json.JSONObject().apply {
                            put("type", "clipboard_sync")
                            put("text", text)
                        })
                    }
                }
            }
            Intent.ACTION_SEND_MULTIPLE -> {
                val uris = intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM) ?: return
                for (uri in uris) {
                    startService(Intent(this, NearLinkService::class.java).apply {
                        action = NearLinkService.ACTION_SEND_FILE
                        putExtra(NearLinkService.EXTRA_FILE_URI, uri.toString())
                    })
                }
            }
        }
    }
}

@Composable
private fun NearLinkScreen() {
    val context = LocalContext.current
    var host by remember { mutableStateOf(NearLinkService.discoveredHost.orEmpty()) }
    var pin by remember { mutableStateOf("") }
    var statusText by remember { mutableStateOf(NearLinkService.lastStatusText) }
    var connected by remember { mutableStateOf(NearLinkService.isConnected) }
    var pairedPc by remember { mutableStateOf(NearLinkService.pairedPcName) }
    var notifAccess by remember { mutableStateOf(hasNotificationListenerAccess(context)) }
    var dndAccess by remember { mutableStateOf(hasDndAccess(context)) }
    var mediaSmsPhoneAccess by remember { mutableStateOf(hasFeaturePermissions(context)) }
    var batteryUnrestricted by remember { mutableStateOf(isBatteryUnrestricted(context)) }
    var touchAccess by remember { mutableStateOf(NearLinkAccessibilityService.instance != null) }
    var overlayAccess by remember { mutableStateOf(Settings.canDrawOverlays(context)) }
    var transferName by remember { mutableStateOf(NearLinkService.transferFileName) }
    var transferDir by remember { mutableStateOf(NearLinkService.transferDirection) }
    var transferProg by remember { mutableStateOf(NearLinkService.transferProgress) }

    val filePickerLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.OpenDocument()
    ) { uri ->
        if (uri != null) {
            val intent = Intent(context, NearLinkService::class.java).apply {
                action = NearLinkService.ACTION_SEND_FILE
                putExtra(NearLinkService.EXTRA_FILE_URI, uri.toString())
            }
            context.startService(intent)
        }
    }

    val permLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestMultiplePermissions()
    ) {
        mediaSmsPhoneAccess = hasFeaturePermissions(context)
    }

    DisposableEffect(Unit) {
        NearLinkService.onStateChanged = {
            if (host.isBlank() && !NearLinkService.discoveredHost.isNullOrBlank()) {
                host = NearLinkService.discoveredHost.orEmpty()
            }
            statusText = NearLinkService.lastStatusText
            connected = NearLinkService.isConnected
            pairedPc = NearLinkService.pairedPcName
            notifAccess = hasNotificationListenerAccess(context)
            dndAccess = hasDndAccess(context)
            transferName = NearLinkService.transferFileName
            transferDir = NearLinkService.transferDirection
            transferProg = NearLinkService.transferProgress
            batteryUnrestricted = isBatteryUnrestricted(context)
            touchAccess = NearLinkAccessibilityService.instance != null
            overlayAccess = Settings.canDrawOverlays(context)
        }
        onDispose {
            NearLinkService.onStateChanged = null
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .systemBarsPadding()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 20.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp)
    ) {
        // Header
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Column {
                Text(
                    text = "NearLink",
                    style = MaterialTheme.typography.headlineMedium,
                    fontWeight = FontWeight.Bold
                )
                Text(
                    text = "Link to Windows Companion",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            }
            StatusPill(connected = connected)
        }

        // Connected PC Hero Card
        Card(
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(18.dp),
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
        ) {
            Column(
                modifier = Modifier.padding(18.dp),
                verticalArrangement = Arrangement.spacedBy(14.dp)
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    Box(
                        modifier = Modifier
                            .size(48.dp)
                            .clip(RoundedCornerShape(14.dp))
                            .background(Color(0xFF23304A)),
                        contentAlignment = Alignment.Center
                    ) {
                        Text(
                            text = "PC",
                            color = MaterialTheme.colorScheme.primary,
                            fontWeight = FontWeight.Bold
                        )
                    }
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = pairedPc ?: "No PC paired yet",
                            style = MaterialTheme.typography.titleMedium,
                            fontWeight = FontWeight.SemiBold
                        )
                        Text(
                            text = statusText,
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                    }
                }

                if (!NearLinkService.discoveredHost.isNullOrBlank()) {
                    Text(
                        text = "LAN Discovered: ${NearLinkService.discoveredHost}",
                        style = MaterialTheme.typography.labelMedium,
                        color = MaterialTheme.colorScheme.primary
                    )
                }

                if (!pairedPc.isNullOrBlank()) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        Button(
                            onClick = {
                                val intent = Intent(context, NearLinkService::class.java).apply {
                                    action = if (connected) NearLinkService.ACTION_DISCONNECT else NearLinkService.ACTION_CONNECT
                                }
                                ContextCompat.startForegroundService(context, intent)
                            },
                            modifier = Modifier.weight(1f),
                            shape = RoundedCornerShape(12.dp)
                        ) {
                            Text(if (connected) "Disconnect" else "Connect Now")
                        }
                        OutlinedButton(
                            onClick = {
                                val intent = Intent(context, NearLinkService::class.java).apply {
                                    action = NearLinkService.ACTION_FORGET
                                }
                                context.startService(intent)
                            },
                            shape = RoundedCornerShape(12.dp),
                            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
                        ) {
                            Text("Forget PC")
                        }
                    }

                    if (connected) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(10.dp)
                        ) {
                            OutlinedButton(
                                onClick = {
                                    val intent = Intent(context, NearLinkService::class.java).apply {
                                        action = NearLinkService.ACTION_SEND_CLIPBOARD
                                    }
                                    context.startService(intent)
                                },
                                modifier = Modifier.weight(1f),
                                shape = RoundedCornerShape(12.dp),
                                border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
                            ) {
                                Text("Send Clipboard")
                            }
                            OutlinedButton(
                                onClick = { filePickerLauncher.launch(arrayOf("*/*")) },
                                modifier = Modifier.weight(1f),
                                shape = RoundedCornerShape(12.dp),
                                border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
                            ) {
                                Text("Send File")
                            }
                        }
                    }
                }
            }
        }

        // Active File Transfer Circular Progress Card
        if (!transferName.isNullOrBlank()) {
            Card(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(18.dp),
                colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
                border = BorderStroke(1.dp, MaterialTheme.colorScheme.primary)
            ) {
                Row(
                    modifier = Modifier.padding(16.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(16.dp)
                ) {
                    Box(contentAlignment = Alignment.Center) {
                        CircularProgressIndicator(
                            progress = { transferProg },
                            modifier = Modifier.size(48.dp),
                            strokeWidth = 4.dp,
                            color = MaterialTheme.colorScheme.primary,
                            trackColor = MaterialTheme.colorScheme.surfaceVariant
                        )
                        Text(
                            text = "${(transferProg * 100).toInt()}%",
                            style = MaterialTheme.typography.labelSmall,
                            fontWeight = FontWeight.Bold
                        )
                    }
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = transferDir ?: "Transferring",
                            style = MaterialTheme.typography.labelMedium,
                            color = MaterialTheme.colorScheme.primary
                        )
                        Text(
                            text = transferName.orEmpty(),
                            style = MaterialTheme.typography.bodyMedium,
                            fontWeight = FontWeight.SemiBold
                        )
                    }
                }
            }
        }

        // First-time Pairing Card (hidden once paired)
        if (pairedPc.isNullOrBlank()) {
            Card(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(18.dp),
                colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
                border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
            ) {
                Column(
                    modifier = Modifier.padding(18.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    Text(
                        text = "Pair with your PC",
                        style = MaterialTheme.typography.titleMedium,
                        fontWeight = FontWeight.SemiBold
                    )
                    Text(
                        text = "Enter the LAN IP and 6-digit PIN shown in NearLink on Windows. You only need to do this once.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                    OutlinedTextField(
                        value = host,
                        onValueChange = { host = it },
                        label = { Text("PC LAN IP") },
                        singleLine = true,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    )
                    OutlinedTextField(
                        value = pin,
                        onValueChange = { pin = it },
                        label = { Text("6-Digit Pairing PIN") },
                        singleLine = true,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    )
                    Button(
                        onClick = {
                            val intent = Intent(context, NearLinkService::class.java).apply {
                                action = NearLinkService.ACTION_CONNECT
                                putExtra(NearLinkService.EXTRA_HOST, host)
                                putExtra(NearLinkService.EXTRA_PIN, pin)
                            }
                            ContextCompat.startForegroundService(context, intent)
                        },
                        enabled = host.isNotBlank() && pin.isNotBlank(),
                        modifier = Modifier.fillMaxWidth(),
                        shape = RoundedCornerShape(12.dp)
                    ) {
                        Text("Pair & Connect")
                    }
                }
            }
        }

        // Permissions Checklist Card
        Card(
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(18.dp),
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
        ) {
            Column(
                modifier = Modifier.padding(18.dp),
                verticalArrangement = Arrangement.spacedBy(14.dp)
            ) {
                Text(
                    text = "Permissions",
                    style = MaterialTheme.typography.titleMedium,
                    fontWeight = FontWeight.SemiBold
                )
                PermissionRow(
                    title = "Notification Access",
                    subtitle = "Sync & reply to notifications on PC",
                    granted = notifAccess,
                    onClick = {
                        context.startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
                    }
                )
                PermissionRow(
                    title = "Do Not Disturb Access",
                    subtitle = "Toggle Silent, Vibrate & DND from PC",
                    granted = dndAccess,
                    onClick = {
                        context.startActivity(Intent(Settings.ACTION_NOTIFICATION_POLICY_ACCESS_SETTINGS))
                    }
                )
                PermissionRow(
                    title = "Photos, SMS & Calls",
                    subtitle = "Enable gallery, SMS threads, and call controls",
                    granted = mediaSmsPhoneAccess,
                    onClick = {
                        permLauncher.launch(requiredFeaturePermissions())
                    }
                )
                PermissionRow(
                    title = "Touch Control (App Mirroring)",
                    subtitle = "Allow controlling streamed phone screen from PC",
                    granted = touchAccess,
                    onClick = {
                        context.startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
                    }
                )
                if (!touchAccess) {
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(10.dp))
                            .background(MaterialTheme.colorScheme.surfaceVariant)
                            .padding(12.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Text(
                            text = "Android 13+ note: If 'NearLink Touch Control' in Accessibility -> Installed apps is greyed out or unresponsive, open App Info -> ⋮ (top-right) -> Allow restricted settings, then enable it.",
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                        OutlinedButton(
                            onClick = {
                                val intent = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
                                    data = Uri.parse("package:${context.packageName}")
                                }
                                context.startActivity(intent)
                            },
                            shape = RoundedCornerShape(10.dp),
                            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline)
                        ) {
                            Text("Open NearLink App Info")
                        }
                    }
                }
                PermissionRow(
                    title = "Appear on Top (App Launch)",
                    subtitle = "Allow opening apps & stream prompt from background",
                    granted = overlayAccess,
                    onClick = {
                        val intent = Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION).apply {
                            data = Uri.parse("package:${context.packageName}")
                        }
                        context.startActivity(intent)
                    }
                )
                PermissionRow(
                    title = "Unrestricted Background",
                    subtitle = "Prevent Android from sleeping NearLink",
                    granted = batteryUnrestricted,
                    onClick = {
                        val intent = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS).apply {
                            data = Uri.parse("package:${context.packageName}")
                        }
                        context.startActivity(intent)
                    }
                )
            }
        }

        Spacer(modifier = Modifier.height(8.dp))
    }
}

@Composable
private fun StatusPill(connected: Boolean) {
    val dotColor = if (connected) Color(0xFF22C55E) else Color(0xFFF59E0B)
    val bgColor = if (connected) Color(0xFF132A1C) else Color(0xFF2A2112)
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(50))
            .background(bgColor)
            .padding(horizontal = 12.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp)
    ) {
        Box(
            modifier = Modifier
                .size(8.dp)
                .clip(CircleShape)
                .background(dotColor)
        )
        Text(
            text = if (connected) "Connected" else "Standby",
            style = MaterialTheme.typography.labelMedium,
            color = dotColor,
            fontWeight = FontWeight.SemiBold
        )
    }
}

@Composable
private fun PermissionRow(
    title: String,
    subtitle: String,
    granted: Boolean,
    onClick: () -> Unit
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Box(
            modifier = Modifier
                .size(10.dp)
                .clip(CircleShape)
                .background(if (granted) Color(0xFF22C55E) else Color(0xFFF59E0B))
        )
        Column(modifier = Modifier.weight(1f)) {
            Text(text = title, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium)
            Text(
                text = subtitle,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )
        }
        Button(
            onClick = onClick,
            shape = RoundedCornerShape(10.dp),
            colors = if (granted) {
                ButtonDefaults.buttonColors(
                    containerColor = Color(0xFF132A1C),
                    contentColor = Color(0xFF22C55E)
                )
            } else {
                ButtonDefaults.buttonColors()
            }
        ) {
            Text(if (granted) "Granted" else "Enable")
        }
    }
}

private fun hasNotificationListenerAccess(context: Context): Boolean {
    val flat = Settings.Secure.getString(context.contentResolver, "enabled_notification_listeners").orEmpty()
    val cn = ComponentName(context, NearLinkNotificationListener::class.java).flattenToString()
    return flat.contains(cn)
}

private fun hasDndAccess(context: Context): Boolean {
    val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
    return nm.isNotificationPolicyAccessGranted
}

private fun requiredFeaturePermissions(): Array<String> {
    val list = mutableListOf(
        Manifest.permission.READ_SMS,
        Manifest.permission.SEND_SMS,
        Manifest.permission.READ_PHONE_STATE,
        Manifest.permission.READ_CALL_LOG,
        Manifest.permission.CALL_PHONE,
        Manifest.permission.ANSWER_PHONE_CALLS,
    )
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
        list.add(Manifest.permission.READ_MEDIA_IMAGES)
    } else {
        list.add(Manifest.permission.READ_EXTERNAL_STORAGE)
    }
    return list.toTypedArray()
}

private fun hasFeaturePermissions(context: Context): Boolean =
    requiredFeaturePermissions().all {
        ContextCompat.checkSelfPermission(context, it) == PackageManager.PERMISSION_GRANTED
    }

private fun isBatteryUnrestricted(context: Context): Boolean {
    val pm = context.getSystemService(Context.POWER_SERVICE) as PowerManager
    return pm.isIgnoringBatteryOptimizations(context.packageName)
}
