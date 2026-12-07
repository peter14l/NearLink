package com.nearlink.companion

import android.Manifest
import android.app.NotificationManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.projection.MediaProjectionManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.os.PowerManager
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.AttachFile
import androidx.compose.material.icons.rounded.BatteryChargingFull
import androidx.compose.material.icons.rounded.BatteryFull
import androidx.compose.material.icons.rounded.BluetoothConnected
import androidx.compose.material.icons.rounded.BluetoothDisabled
import androidx.compose.material.icons.rounded.Cast
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.ContentPaste
import androidx.compose.material.icons.rounded.Description
import androidx.compose.material.icons.rounded.DoNotDisturb
import androidx.compose.material.icons.rounded.Download
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.History
import androidx.compose.material.icons.rounded.Home
import androidx.compose.material.icons.rounded.Image
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.Notifications
import androidx.compose.material.icons.rounded.Person
import androidx.compose.material.icons.rounded.Phone
import androidx.compose.material.icons.rounded.PhoneAndroid
import androidx.compose.material.icons.rounded.PhotoCamera
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.ScreenShare
import androidx.compose.material.icons.rounded.Send
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material.icons.rounded.Warning
import androidx.compose.material.icons.rounded.Wifi
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.dynamicDarkColorScheme
import androidx.compose.material3.dynamicLightColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import java.io.File

private val Brand = Color(0xFF4F8CFF)

private val NearLinkDarkScheme = darkColorScheme(
    primary = Brand,
    onPrimary = Color.White,
    background = Color(0xFF0E1116),
    surface = Color(0xFF161A22),
    surfaceVariant = Color(0xFF1E2430),
    onBackground = Color(0xFFF3F4F6),
    onSurface = Color(0xFFF3F4F6),
    onSurfaceVariant = Color(0xFF9CA3AF),
    outline = Color(0xFF2D3545),
)

private val NearLinkLightScheme = lightColorScheme(
    primary = Brand,
    onPrimary = Color.White,
    background = Color(0xFFF6F8FC),
    surface = Color(0xFFFFFFFF),
    surfaceVariant = Color(0xFFEDF1F7),
    onBackground = Color(0xFF11161D),
    onSurface = Color(0xFF11161D),
    onSurfaceVariant = Color(0xFF5B6472),
    outline = Color(0xFFD5DBE4),
)

@Composable
private fun NearLinkTheme(content: @Composable () -> Unit) {
    val context = LocalContext.current
    val dark = isSystemInDarkTheme()
    val colors = when {
        Build.VERSION.SDK_INT >= 31 ->
            if (dark) dynamicDarkColorScheme(context) else dynamicLightColorScheme(context)
        else -> if (dark) NearLinkDarkScheme else NearLinkLightScheme
    }
    MaterialTheme(colorScheme = colors, content = content)
}

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        ContextCompat.startForegroundService(this, Intent(this, NearLinkService::class.java))
        handleShareIntent(intent)
        setContent {
            NearLinkTheme {
                NearLinkApp()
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

// --------------------------------------------------------------------------------------
// UI state
// --------------------------------------------------------------------------------------

private class NearLinkUiState(private val context: Context) {
    var host by mutableStateOf(NearLinkService.discoveredHost.orEmpty())
    var pin by mutableStateOf("")
    var discoveredHost by mutableStateOf(NearLinkService.discoveredHost)
    var statusText by mutableStateOf(NearLinkService.lastStatusText)
    var connected by mutableStateOf(NearLinkService.isConnected)
    var pairedPc by mutableStateOf(NearLinkService.pairedPcName)

    var notifAccess by mutableStateOf(hasNotificationListenerAccess(context))
    var dndAccess by mutableStateOf(hasDndAccess(context))
    var featureAccess by mutableStateOf(hasFeaturePermissions(context))
    var batteryUnrestricted by mutableStateOf(isBatteryUnrestricted(context))
    var touchAccess by mutableStateOf(NearLinkAccessibilityService.instance != null)
    var overlayAccess by mutableStateOf(Settings.canDrawOverlays(context))

    var transferName by mutableStateOf(NearLinkService.transferFileName)
    var transferDir by mutableStateOf(NearLinkService.transferDirection)
    var transferProg by mutableStateOf(NearLinkService.transferProgress)

    var currentDir by mutableStateOf(
        Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS).absolutePath
    )
    var files by mutableStateOf<List<FileItem>>(emptyList())
    var history by mutableStateOf(NearLinkService.getTransferHistory())

    fun refresh() {
        if (host.isBlank() && !NearLinkService.discoveredHost.isNullOrBlank()) {
            host = NearLinkService.discoveredHost.orEmpty()
        }
        discoveredHost = NearLinkService.discoveredHost
        statusText = NearLinkService.lastStatusText
        connected = NearLinkService.isConnected
        pairedPc = NearLinkService.pairedPcName
        notifAccess = hasNotificationListenerAccess(context)
        dndAccess = hasDndAccess(context)
        featureAccess = hasFeaturePermissions(context)
        batteryUnrestricted = isBatteryUnrestricted(context)
        touchAccess = NearLinkAccessibilityService.instance != null
        overlayAccess = Settings.canDrawOverlays(context)
        transferName = NearLinkService.transferFileName
        transferDir = NearLinkService.transferDirection
        transferProg = NearLinkService.transferProgress
        history = NearLinkService.getTransferHistory()
    }

    fun loadFiles() {
        files = NearLinkService.listFilesInDir(currentDir)
    }
}

@Composable
private fun rememberNearLinkState(): NearLinkUiState {
    val context = LocalContext.current
    val state = remember { NearLinkUiState(context) }
    DisposableEffect(Unit) {
        NearLinkService.onStateChanged = { state.refresh() }
        state.refresh()
        onDispose { NearLinkService.onStateChanged = null }
    }
    LaunchedEffect(state.currentDir) { state.loadFiles() }
    return state
}

// --------------------------------------------------------------------------------------
// App shell + navigation
// --------------------------------------------------------------------------------------

private data class Dest(val route: String, val label: String, val icon: ImageVector)

private val Destinations = listOf(
    Dest("home", "Home", Icons.Rounded.Home),
    Dest("activity", "Activity", Icons.Rounded.History),
    Dest("files", "Files", Icons.Rounded.Folder),
    Dest("settings", "Settings", Icons.Rounded.Settings),
)

@Composable
private fun NearLinkApp() {
    val navController = rememberNavController()
    val backStack by navController.currentBackStackEntryAsState()
    val route = backStack?.destination?.route
    val state = rememberNearLinkState()
    val showBar = Destinations.any { it.route == route }

    Scaffold(
        bottomBar = {
            if (showBar) {
                NavigationBar(containerColor = MaterialTheme.colorScheme.surface) {
                    Destinations.forEach { dest ->
                        val selected = route == dest.route
                        NavigationBarItem(
                            selected = selected,
                            onClick = {
                                navController.navigate(dest.route) {
                                    popUpTo(navController.graph.startDestinationId) { saveState = true }
                                    launchSingleTop = true
                                    restoreState = true
                                }
                            },
                            icon = { Icon(dest.icon, contentDescription = dest.label) },
                            label = { Text(dest.label) },
                            colors = NavigationBarItemDefaults.colors(
                                selectedIconColor = MaterialTheme.colorScheme.onPrimary,
                                selectedTextColor = MaterialTheme.colorScheme.primary,
                                indicatorColor = MaterialTheme.colorScheme.primary,
                            ),
                        )
                    }
                }
            }
        }
    ) { padding ->
        NavHost(
            navController = navController,
            startDestination = "home",
            modifier = Modifier.padding(padding),
        ) {
            composable("home") { HomeScreen(state, navController) }
            composable("pair") { PairingScreen(state, navController) }
            composable("activity") { ActivityScreen(state) }
            composable("files") { FilesScreen(state) }
            composable("settings") { SettingsScreen(state) }
        }
    }
}

// --------------------------------------------------------------------------------------
// Home
// --------------------------------------------------------------------------------------

@Composable
private fun HomeScreen(state: NearLinkUiState, navController: androidx.navigation.NavController) {
    val context = LocalContext.current

    val filePicker = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.OpenDocument()
    ) { uri ->
        if (uri != null) {
            context.startService(Intent(context, NearLinkService::class.java).apply {
                action = NearLinkService.ACTION_SEND_FILE
                putExtra(NearLinkService.EXTRA_FILE_URI, uri.toString())
            })
        }
    }

    val screenshotLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.StartActivityForResult()
    ) { result ->
        val code = result.resultCode
        val dat = result.data
        if (code == android.app.Activity.RESULT_OK && dat != null) {
            NearLinkService.instance?.captureSingleScreenshot(code, dat)
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .systemBarsPadding()
            .padding(horizontal = 20.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        HomeHeader(state)

        if (state.pairedPc.isNullOrBlank()) {
            PairingCta(onClick = { navController.navigate("pair") })
        } else {
            DeviceHeroCard(state)
        }

        if (!state.transferName.isNullOrBlank()) {
            TransferCard(state.transferDir, state.transferName.orEmpty(), state.transferProg)
        }

        if (state.pairedPc.isNullOrBlank() && !state.discoveredHost.isNullOrBlank()) {
            Text(
                text = "Discovered on LAN: ${state.discoveredHost}",
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.primary,
            )
        }

        QuickActions(
            onRing = {
                NearLinkService.sendIfConnected(org.json.JSONObject().apply { put("type", "ring_phone") })
            },
            onClipboard = {
                context.startService(Intent(context, NearLinkService::class.java).apply {
                    action = NearLinkService.ACTION_SEND_CLIPBOARD
                })
            },
            onFile = { filePicker.launch(arrayOf("*/*")) },
            onScreenshot = {
                val mgr = context.getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
                screenshotLauncher.launch(mgr.createScreenCaptureIntent())
            },
            onDnd = { context.startActivity(Intent(Settings.ACTION_NOTIFICATION_POLICY_ACCESS_SETTINGS)) },
        )

        SummaryTile(
            icon = Icons.Rounded.History,
            title = "Transfer history",
            count = state.history.size,
            onClick = { navController.navigate("activity") },
        )
        SummaryTile(
            icon = Icons.Rounded.Folder,
            title = "Downloads",
            count = state.files.size,
            onClick = { navController.navigate("files") },
        )
    }
}

@Composable
private fun HomeHeader(state: NearLinkUiState) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column {
            Text("NearLink", style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Bold)
            Text(
                "NearLink Companion",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        StatusPill(connected = state.connected)
    }
}

@Composable
private fun PairingCta(onClick: () -> Unit) {
    Card(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(20.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline),
    ) {
        Column(
            modifier = Modifier.padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            Icon(
                Icons.Rounded.PhoneAndroid,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.primary,
                modifier = Modifier.size(40.dp),
            )
            Text("Pair with your PC", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
            Text(
                "Connect to your Windows or Linux PC over your local network. Pair once with a 6-digit PIN.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Button(onClick = onClick, modifier = Modifier.fillMaxWidth(), shape = RoundedCornerShape(12.dp)) {
                Icon(Icons.Rounded.Add, contentDescription = null, modifier = Modifier.size(18.dp))
                Spacer(Modifier.size(8.dp))
                Text("Pair a new PC")
            }
        }
    }
}

@Composable
private fun DeviceHeroCard(state: NearLinkUiState) {
    val context = LocalContext.current
    Card(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(20.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
        border = BorderStroke(1.dp, if (state.connected) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.outline),
    ) {
        Column(
            modifier = Modifier.padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(14.dp),
            ) {
                Box(
                    modifier = Modifier
                        .size(52.dp)
                        .clip(RoundedCornerShape(16.dp))
                        .background(MaterialTheme.colorScheme.surfaceVariant),
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        if (state.connected) Icons.Rounded.BluetoothConnected else Icons.Rounded.BluetoothDisabled,
                        contentDescription = null,
                        tint = if (state.connected) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.size(28.dp),
                    )
                }
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        state.pairedPc ?: "Paired PC",
                        style = MaterialTheme.typography.titleMedium,
                        fontWeight = FontWeight.SemiBold,
                    )
                    Text(
                        state.statusText,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Button(
                    onClick = {
                        context.startForegroundService(
                            Intent(context, NearLinkService::class.java).apply {
                                action = if (state.connected) NearLinkService.ACTION_DISCONNECT else NearLinkService.ACTION_CONNECT
                            }
                        )
                    },
                    modifier = Modifier.weight(1f),
                    shape = RoundedCornerShape(12.dp),
                ) { Text(if (state.connected) "Disconnect" else "Connect now") }
                OutlinedButton(
                    onClick = {
                        context.startService(Intent(context, NearLinkService::class.java).apply {
                            action = NearLinkService.ACTION_FORGET
                        })
                    },
                    shape = RoundedCornerShape(12.dp),
                    border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline),
                ) { Text("Forget") }
            }
        }
    }
}

@Composable
private fun TransferCard(direction: String?, name: String, progress: Float) {
    Card(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(20.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.primary),
    ) {
        Row(
            modifier = Modifier.padding(16.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            Box(contentAlignment = Alignment.Center) {
                CircularProgressIndicator(
                    progress = { progress },
                    modifier = Modifier.size(52.dp),
                    strokeWidth = 4.dp,
                    color = MaterialTheme.colorScheme.primary,
                    trackColor = MaterialTheme.colorScheme.surfaceVariant,
                )
                Text(
                    "${(progress * 100).toInt()}%",
                    style = MaterialTheme.typography.labelSmall,
                    fontWeight = FontWeight.Bold,
                )
            }
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    direction ?: "Transferring",
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.primary,
                )
                Text(name, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.SemiBold)
            }
            Icon(Icons.Rounded.Cast, contentDescription = null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
private fun QuickActions(
    onRing: () -> Unit,
    onClipboard: () -> Unit,
    onFile: () -> Unit,
    onScreenshot: () -> Unit,
    onDnd: () -> Unit,
) {
    Card(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(20.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline),
    ) {
        Column(
            modifier = Modifier.padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text("Quick actions", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                QuickAction(Icons.Rounded.Phone, "Ring", onRing)
                QuickAction(Icons.Rounded.ContentPaste, "Clipboard", onClipboard)
                QuickAction(Icons.Rounded.AttachFile, "File", onFile)
                QuickAction(Icons.Rounded.PhotoCamera, "Screenshot", onScreenshot)
                QuickAction(Icons.Rounded.DoNotDisturb, "DND", onDnd)
            }
        }
    }
}

@Composable
private fun RowScope.QuickAction(icon: ImageVector, label: String, onClick: () -> Unit) {
    Column(
        modifier = Modifier
            .weight(1f)
            .clip(RoundedCornerShape(14.dp))
            .clickable(onClick = onClick)
            .padding(vertical = 8.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Box(
            modifier = Modifier
                .size(44.dp)
                .clip(CircleShape)
                .background(MaterialTheme.colorScheme.surfaceVariant),
            contentAlignment = Alignment.Center,
        ) {
            Icon(icon, contentDescription = label, tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(22.dp))
        }
        Text(label, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable
private fun SummaryTile(icon: ImageVector, title: String, count: Int, onClick: () -> Unit) {
    Card(
        modifier = Modifier.fillMaxWidth().clickable(onClick = onClick),
        shape = RoundedCornerShape(16.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline),
    ) {
        Row(
            modifier = Modifier.padding(16.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            Box(
                modifier = Modifier.size(40.dp).clip(RoundedCornerShape(12.dp)).background(MaterialTheme.colorScheme.surfaceVariant),
                contentAlignment = Alignment.Center,
            ) { Icon(icon, contentDescription = null, tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(20.dp)) }
            Text(title, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Medium, modifier = Modifier.weight(1f))
            Text("$count", style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Icon(Icons.Rounded.ChevronRight, contentDescription = null, tint = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(16.dp))
        }
    }
}

@Composable
private fun StatusPill(connected: Boolean) {
    val dot = if (connected) Color(0xFF22C55E) else Color(0xFFF59E0B)
    val bg = if (connected) Color(0x1F22C55E) else Color(0x1FF59E0B)
    Row(
        modifier = Modifier.clip(RoundedCornerShape(50)).background(bg).padding(horizontal = 12.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Box(modifier = Modifier.size(8.dp).clip(CircleShape).background(dot))
        Text(
            if (connected) "Connected" else "Standby",
            style = MaterialTheme.typography.labelMedium,
            color = dot,
            fontWeight = FontWeight.SemiBold,
        )
    }
}

// --------------------------------------------------------------------------------------
// Pairing
// --------------------------------------------------------------------------------------

@Composable
private fun PairingScreen(state: NearLinkUiState, navController: androidx.navigation.NavController) {
    val context = LocalContext.current
    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .systemBarsPadding()
            .padding(horizontal = 20.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            OutlinedButton(onClick = { navController.popBackStack() }, shape = RoundedCornerShape(12.dp)) {
                Icon(Icons.AutoMirrored.Rounded.ArrowBack, contentDescription = "Back")
            }
            Text("Pair with your PC", style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold)
        }

        if (!state.discoveredHost.isNullOrBlank()) {
            Card(
                modifier = Modifier.fillMaxWidth().clickable { state.host = state.discoveredHost.orEmpty() },
                shape = RoundedCornerShape(16.dp),
                colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
                border = BorderStroke(1.dp, MaterialTheme.colorScheme.primary),
            ) {
                Row(
                    modifier = Modifier.padding(16.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Icon(Icons.Rounded.Wifi, contentDescription = null, tint = MaterialTheme.colorScheme.primary)
                    Column(modifier = Modifier.weight(1f)) {
                        Text("Discovered on LAN", style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.primary)
                        Text(state.discoveredHost.orEmpty(), style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium)
                    }
                    Icon(Icons.Rounded.Add, contentDescription = null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
        }

        OutlinedTextField(
            value = state.host,
            onValueChange = { state.host = it },
            label = { Text("PC LAN IP") },
            singleLine = true,
            shape = RoundedCornerShape(12.dp),
            modifier = Modifier.fillMaxWidth(),
        )
        OutlinedTextField(
            value = state.pin,
            onValueChange = { state.pin = it.filter { c -> c.isDigit() }.take(6) },
            label = { Text("6-digit pairing PIN") },
            singleLine = true,
            shape = RoundedCornerShape(12.dp),
            modifier = Modifier.fillMaxWidth(),
        )

        Button(
            onClick = {
                context.startForegroundService(Intent(context, NearLinkService::class.java).apply {
                    action = NearLinkService.ACTION_CONNECT
                    putExtra(NearLinkService.EXTRA_HOST, state.host.trim())
                    putExtra(NearLinkService.EXTRA_PIN, state.pin.trim())
                })
                state.pin = ""
                navController.popBackStack()
            },
            enabled = state.host.isNotBlank() && state.pin.length == 6,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(12.dp),
        ) { Text("Pair & connect") }

        Text(
            "The PIN is shown in NearLink on your PC. Pairing only needs to be done once.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

// --------------------------------------------------------------------------------------
// Activity (transfer history)
// --------------------------------------------------------------------------------------

@Composable
private fun ActivityScreen(state: NearLinkUiState) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .systemBarsPadding()
            .padding(horizontal = 20.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Text("Activity", style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Bold)
        if (state.history.isEmpty()) {
            EmptyState(Icons.Rounded.History, "No transfers yet")
        } else {
            LazyColumn(
                modifier = Modifier.fillMaxSize(),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                items(state.history) { t ->
                    TransferRow(t)
                }
            }
        }
    }
}

@Composable
private fun TransferRow(t: TransferRecord) {
    val sending = t.direction == "Sending"
    Card(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(14.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline),
    ) {
        Row(
            modifier = Modifier.padding(14.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Box(
                modifier = Modifier
                    .size(40.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(if (sending) MaterialTheme.colorScheme.primary else Color(0xFF22C55E)),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    if (sending) Icons.Rounded.Send else Icons.Rounded.Download,
                    contentDescription = null,
                    tint = Color.White,
                    modifier = Modifier.size(18.dp),
                )
            }
            Column(modifier = Modifier.weight(1f)) {
                Text(t.name, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium)
                Text(
                    "${t.direction} • ${t.status}",
                    style = MaterialTheme.typography.labelSmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            Text(
                "${(t.size / 1024).coerceAtLeast(0)} KB",
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

// --------------------------------------------------------------------------------------
// Files
// --------------------------------------------------------------------------------------

@Composable
private fun FilesScreen(state: NearLinkUiState) {
    val rootDir = Environment.getExternalStorageDirectory().absolutePath
    val parentDir = File(state.currentDir).parent
    val canGoUp = state.currentDir != rootDir && parentDir != null && state.currentDir != "/"
    Column(
        modifier = Modifier
            .fillMaxSize()
            .systemBarsPadding()
            .padding(horizontal = 20.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            if (canGoUp && parentDir != null) {
                OutlinedButton(
                    onClick = { state.currentDir = parentDir; state.loadFiles() },
                    shape = RoundedCornerShape(12.dp),
                ) {
                    Icon(Icons.AutoMirrored.Rounded.ArrowBack, contentDescription = "Up", modifier = Modifier.size(18.dp))
                }
            } else {
                Icon(Icons.Rounded.Folder, contentDescription = null, tint = MaterialTheme.colorScheme.primary)
            }
            Column(modifier = Modifier.weight(1f)) {
                Text("Files", style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Bold)
                Text(state.currentDir, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1)
            }
            OutlinedButton(onClick = { state.loadFiles() }, shape = RoundedCornerShape(12.dp)) {
                Icon(Icons.Rounded.Refresh, contentDescription = "Refresh", modifier = Modifier.size(18.dp))
            }
        }
        HorizontalDivider(color = MaterialTheme.colorScheme.outline)
        if (state.files.isEmpty()) {
            EmptyState(Icons.Rounded.Folder, "Empty folder")
        } else {
            val sortedFiles = state.files.sortedWith(compareByDescending<FileItem> { it.isDirectory }.thenBy(String.CASE_INSENSITIVE_ORDER) { it.name })
            LazyColumn(
                modifier = Modifier.fillMaxSize(),
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                items(sortedFiles) { f ->
                    FileRow(f) {
                        if (f.isDirectory) {
                            state.currentDir = f.path
                            state.loadFiles()
                        } else {
                            NearLinkService.instance?.sendFileByPath(f.path)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun FileRow(f: FileItem, onClick: () -> Unit) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 14.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Icon(
            when {
                f.isDirectory -> Icons.Rounded.Folder
                f.isImage -> Icons.Rounded.Image
                else -> Icons.Rounded.Description
            },
            contentDescription = null,
            tint = if (f.isDirectory) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
        )
        Text(f.name, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f), maxLines = 1)
        Text(
            if (f.isDirectory) "folder" else "${(f.size / 1024).coerceAtLeast(0)} KB",
            style = MaterialTheme.typography.labelSmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        if (!f.isDirectory) {
            Icon(Icons.Rounded.Send, contentDescription = "Send", tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(16.dp))
        }
    }
}

// --------------------------------------------------------------------------------------
// Settings
// --------------------------------------------------------------------------------------

@Composable
private fun SettingsScreen(state: NearLinkUiState) {
    val context = LocalContext.current
    val permLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestMultiplePermissions()
    ) { state.refresh() }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .systemBarsPadding()
            .padding(horizontal = 20.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Text("Settings", style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Bold)

        SectionTitle("Permissions")
        PermissionItem(Icons.Rounded.Notifications, "Notification access", "Sync & reply to notifications on PC", state.notifAccess) {
            context.startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
        }
        PermissionItem(Icons.Rounded.DoNotDisturb, "Do Not Disturb access", "Toggle Silent, Vibrate & DND from PC", state.dndAccess) {
            context.startActivity(Intent(Settings.ACTION_NOTIFICATION_POLICY_ACCESS_SETTINGS))
        }
        PermissionItem(Icons.Rounded.Lock, "Photos, SMS & calls", "Gallery, SMS threads, and call controls", state.featureAccess) {
            permLauncher.launch(requiredFeaturePermissions())
        }
        PermissionItem(Icons.Rounded.ScreenShare, "Touch control", "Control the mirrored screen from PC", state.touchAccess) {
            context.startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
        }
        PermissionItem(Icons.Rounded.Cast, "Appear on top", "Open apps & stream prompt from background", state.overlayAccess) {
            context.startActivity(
                Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION).apply {
                    data = Uri.parse("package:${context.packageName}")
                }
            )
        }
        PermissionItem(Icons.Rounded.BatteryFull, "Unrestricted background", "Prevent Android from sleeping NearLink", state.batteryUnrestricted) {
            context.startActivity(
                Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS).apply {
                    data = Uri.parse("package:${context.packageName}")
                }
            )
        }

        if (!state.touchAccess) {
            Card(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(14.dp),
                colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceVariant),
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(
                        "Android 13+ note: if “NearLink Touch Control” is greyed out in Accessibility → Installed apps, open App info → ⋮ → Allow restricted settings, then enable it.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    OutlinedButton(
                        onClick = {
                            context.startActivity(
                                Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
                                    data = Uri.parse("package:${context.packageName}")
                                }
                            )
                        },
                        shape = RoundedCornerShape(10.dp),
                    ) { Text("Open app info") }
                }
            }
        }

        SectionTitle("About")
        Card(
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(14.dp),
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
            border = BorderStroke(1.dp, MaterialTheme.colorScheme.outline),
        ) {
            Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                AboutRow("Version", "0.1.0")
                AboutRow("Package", "com.nearlink.companion")
                AboutRow("Transport", "TLS over TCP 49153 · UDP 49152")
            }
        }
    }
}

@Composable
private fun SectionTitle(text: String) {
    Text(
        text,
        style = MaterialTheme.typography.titleMedium,
        fontWeight = FontWeight.SemiBold,
        color = MaterialTheme.colorScheme.primary,
    )
}

@Composable
private fun PermissionItem(icon: ImageVector, title: String, subtitle: String, granted: Boolean, onClick: () -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Icon(icon, contentDescription = null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
        Column(modifier = Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium)
            Text(subtitle, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Button(
            onClick = onClick,
            shape = RoundedCornerShape(10.dp),
            colors = if (granted) {
                androidx.compose.material3.ButtonDefaults.buttonColors(
                    containerColor = Color(0x1F22C55E),
                    contentColor = Color(0xFF22C55E),
                )
            } else {
                androidx.compose.material3.ButtonDefaults.buttonColors()
            },
        ) {
            if (granted) Icon(Icons.Rounded.Check, contentDescription = null, modifier = Modifier.size(16.dp))
            Text(if (granted) "Granted" else "Enable")
        }
    }
}

@Composable
private fun AboutRow(label: String, value: String) {
    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
        Text(label, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, style = MaterialTheme.typography.bodySmall, fontWeight = FontWeight.Medium)
    }
}

@Composable
private fun EmptyState(icon: ImageVector, text: String) {
    Column(
        modifier = Modifier.fillMaxWidth().padding(vertical = 48.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Icon(icon, contentDescription = null, tint = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(40.dp))
        Text(text, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

// --------------------------------------------------------------------------------------
// Permission helpers
// --------------------------------------------------------------------------------------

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
        Manifest.permission.READ_CONTACTS,
        Manifest.permission.CAMERA,
    )
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
        list.add(Manifest.permission.READ_MEDIA_IMAGES)
        list.add(Manifest.permission.POST_NOTIFICATIONS)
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