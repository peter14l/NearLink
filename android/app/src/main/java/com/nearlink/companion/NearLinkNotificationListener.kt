package com.nearlink.companion

import android.app.Notification
import android.app.RemoteInput
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Bundle
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Base64
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ConcurrentLinkedDeque

class NearLinkNotificationListener : NotificationListenerService() {

    companion object {
        @Volatile
        var instance: NearLinkNotificationListener? = null
            private set

        private val replyActions = ConcurrentHashMap<String, Notification.Action>()
        private val iconCache = ConcurrentHashMap<String, String>()
        private const val MAX_RECENT_NOTIFICATIONS = 60
        private val recentNotifications = ConcurrentLinkedDeque<NotificationItem>()

        fun recentNotifications(): List<NotificationItem> =
            recentNotifications.toTypedArray().toList().reversed()

        fun reply(key: String, replyText: String): Boolean {
            val action = replyActions[key] ?: return false
            val remoteInputs = action.remoteInputs ?: return false
            if (remoteInputs.isEmpty()) return false

            val intent = Intent()
            val results = Bundle()
            for (input in remoteInputs) {
                results.putCharSequence(input.resultKey, replyText)
            }
            RemoteInput.addResultsToIntent(remoteInputs, intent, results)
            return try {
                action.actionIntent.send(instance, 0, intent)
                true
            } catch (_: Exception) {
                false
            }
        }

        fun dismiss(key: String) {
            instance?.cancelNotification(key)
            replyActions.remove(key)
        }

        fun emitActiveNotifications() {
            val svc = instance ?: return
            try {
                svc.activeNotifications?.forEach { sbn ->
                    svc.onNotificationPosted(sbn)
                }
            } catch (_: Exception) {
            }
        }
    }

    override fun onListenerConnected() {
        super.onListenerConnected()
        instance = this
    }

    override fun onListenerDisconnected() {
        if (instance === this) {
            instance = null
        }
        replyActions.clear()
        super.onListenerDisconnected()
    }

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        sbn ?: return
        if (sbn.packageName == packageName) return
        if (NearLinkService.isPackageMuted(this, sbn.packageName)) return

        val extras = sbn.notification.extras
        val title = (extras.getCharSequence(Notification.EXTRA_TITLE)
            ?: extras.getCharSequence(Notification.EXTRA_TITLE_BIG))?.toString().orEmpty()
        val text = (extras.getCharSequence(Notification.EXTRA_TEXT)
            ?: extras.getCharSequence(Notification.EXTRA_BIG_TEXT)
            ?: extras.getCharSequence(Notification.EXTRA_SUB_TEXT))?.toString().orEmpty()
        if (title.isBlank() && text.isBlank()) return

        val isMedia = sbn.notification.category == Notification.CATEGORY_TRANSPORT ||
            extras.containsKey(Notification.EXTRA_MEDIA_SESSION)
        if (isMedia) {
            emitMediaState(sbn, extras, title, text)
            return
        }
        if (sbn.isOngoing ||
            sbn.notification.category == Notification.CATEGORY_PROGRESS ||
            sbn.notification.category == Notification.CATEGORY_SERVICE
        ) return

        val replyAction = sbn.notification.actions?.firstOrNull { action ->
            action.remoteInputs?.isNotEmpty() == true
        }
        if (replyAction != null) {
            replyActions[sbn.key] = replyAction
        } else {
            replyActions.remove(sbn.key)
        }

        val appLabel = try {
            val appInfo = packageManager.getApplicationInfo(sbn.packageName, 0)
            packageManager.getApplicationLabel(appInfo).toString()
        } catch (_: Exception) {
            sbn.packageName
        }

        val iconB64 = iconCache.getOrPut(sbn.packageName) {
            encodeAppIcon(sbn.packageName)
        }

        recentNotifications.addFirst(
            NotificationItem(
                packageName = sbn.packageName,
                appLabel = appLabel,
                title = title,
                text = text,
                time = sbn.postTime,
                iconB64 = iconB64.takeIf { it.isNotEmpty() }
            )
        )
        while (recentNotifications.size > MAX_RECENT_NOTIFICATIONS) recentNotifications.removeLast()

        val msg = JSONObject().apply {
            put("type", "notification_posted")
            put("id", sbn.key)
            put("packageName", sbn.packageName)
            put("appName", appLabel)
            put("title", title)
            put("text", text)
            put("timestamp", sbn.postTime)
            put("canReply", replyAction != null)
            if (iconB64.isNotEmpty()) put("appIconBase64", iconB64)
        }
        NearLinkService.sendIfConnected(msg)
    }

    private fun emitMediaState(sbn: StatusBarNotification, extras: android.os.Bundle, title: String, text: String) {
        val album = extras.getCharSequence(Notification.EXTRA_SUB_TEXT)?.toString().orEmpty()
        val artB64 = try {
            val icon = sbn.notification.getLargeIcon()
            val drawable = icon?.loadDrawable(this)
            if (drawable != null) {
                val size = 128
                val bmp = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
                val canvas = Canvas(bmp)
                drawable.setBounds(0, 0, size, size)
                drawable.draw(canvas)
                val baos = ByteArrayOutputStream()
                bmp.compress(Bitmap.CompressFormat.JPEG, 85, baos)
                Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
            } else {
                ""
            }
        } catch (_: Exception) {
            ""
        }
        NearLinkService.sendIfConnected(JSONObject().apply {
            put("type", "media_state")
            put("mediaTitle", title)
            put("mediaArtist", text)
            put("mediaAlbum", album)
            put("mediaIsPlaying", true)
            if (artB64.isNotEmpty()) put("mediaArtBase64", artB64)
        })
    }

    private fun encodeAppIcon(pkg: String): String {
        return try {
            val drawable = packageManager.getApplicationIcon(pkg)
            val size = 96
            val bmp = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
            val canvas = Canvas(bmp)
            drawable.setBounds(0, 0, size, size)
            drawable.draw(canvas)
            val baos = ByteArrayOutputStream()
            bmp.compress(Bitmap.CompressFormat.PNG, 100, baos)
            Base64.encodeToString(baos.toByteArray(), Base64.NO_WRAP)
        } catch (_: Exception) {
            ""
        }
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification?) {
        sbn ?: return
        replyActions.remove(sbn.key)
        val msg = JSONObject().apply {
            put("type", "notification_removed")
            put("id", sbn.key)
        }
        NearLinkService.sendIfConnected(msg)
    }
}
