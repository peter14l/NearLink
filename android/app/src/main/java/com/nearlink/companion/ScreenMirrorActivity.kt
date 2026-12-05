package com.nearlink.companion

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.media.projection.MediaProjectionManager
import android.os.Bundle

class ScreenMirrorActivity : Activity() {

    companion object {
        private const val REQ_CAPTURE = 5001
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val mgr = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
        startActivityForResult(mgr.createScreenCaptureIntent(), REQ_CAPTURE)
    }

    @Suppress("DEPRECATION")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == REQ_CAPTURE && resultCode == RESULT_OK && data != null) {
            val intent = Intent(this, NearLinkService::class.java).apply {
                action = NearLinkService.ACTION_START_PROJECTION
                putExtra(NearLinkService.EXTRA_RESULT_CODE, resultCode)
                putExtra(NearLinkService.EXTRA_RESULT_DATA, data)
            }
            startService(intent)
        }
        finish()
    }
}
