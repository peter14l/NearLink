package com.nearlink.companion

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.graphics.Path
import android.view.accessibility.AccessibilityEvent

class NearLinkAccessibilityService : AccessibilityService() {

    companion object {
        @Volatile
        var instance: NearLinkAccessibilityService? = null
            private set
    }

    override fun onServiceConnected() {
        super.onServiceConnected()
        instance = this
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
    }

    override fun onInterrupt() {
    }

    override fun onDestroy() {
        if (instance === this) {
            instance = null
        }
        super.onDestroy()
    }

    fun performTap(xNorm: Float, yNorm: Float) {
        val dm = resources.displayMetrics
        val x = (xNorm.coerceIn(0f, 1f) * dm.widthPixels)
        val y = (yNorm.coerceIn(0f, 1f) * dm.heightPixels)
        val path = Path().apply { moveTo(x, y) }
        val stroke = GestureDescription.StrokeDescription(path, 0, 50)
        dispatchGesture(GestureDescription.Builder().addStroke(stroke).build(), null, null)
    }

    fun performSwipe(x1Norm: Float, y1Norm: Float, x2Norm: Float, y2Norm: Float, durationMs: Long) {
        val dm = resources.displayMetrics
        val x1 = x1Norm.coerceIn(0f, 1f) * dm.widthPixels
        val y1 = y1Norm.coerceIn(0f, 1f) * dm.heightPixels
        val x2 = x2Norm.coerceIn(0f, 1f) * dm.widthPixels
        val y2 = y2Norm.coerceIn(0f, 1f) * dm.heightPixels
        val path = Path().apply {
            moveTo(x1, y1)
            lineTo(x2, y2)
        }
        val stroke = GestureDescription.StrokeDescription(path, 0, durationMs.coerceIn(60L, 1200L))
        dispatchGesture(GestureDescription.Builder().addStroke(stroke).build(), null, null)
    }

    fun performNav(action: String) {
        when (action) {
            "back" -> performGlobalAction(GLOBAL_ACTION_BACK)
            "home" -> performGlobalAction(GLOBAL_ACTION_HOME)
            "recents" -> performGlobalAction(GLOBAL_ACTION_RECENTS)
        }
    }
}
