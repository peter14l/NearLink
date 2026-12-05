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

class NearLinkNotificationListener : NotificationListenerService() {

    companion object {
        @Volatile
        var instance: NearLinkNotificationListener? = null
            private set

        private val replyActions = ConcurrentHashMap<String, Notification.Action>()
        private val iconCache = ConcurrentHashMap<String, String>()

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
        if (sbn.packageName == packageName || sbn.isOngoing) return

        val extras = sbn.notification.extras
        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty()
        val text = extras.getCharSequence(Notification.EXTRA_TEXT)?.toString().orEmpty()
        if (title.isBlank() && text.isBlank()) return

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

    private fun encodeAppIcon(pkg: String): String {
        return try {
            val drawable = packageManager.getApplicationIcon(pkg)
            val size = 48
            val bmp = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
            val canvas = Canvas(bmp)
            drawable.setBounds(0, 0, size, size)
            drawable.draw(canvas)
            val baos = ByteArrayOutputStream()
            bmp.compress(Bitmap.CompressFormat.PNG, 90, baos)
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
