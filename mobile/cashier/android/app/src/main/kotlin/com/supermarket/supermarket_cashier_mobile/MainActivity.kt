package com.supermarket.supermarket_cashier_mobile

import android.media.RingtoneManager
import io.flutter.embedding.android.FlutterFragmentActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodChannel

// نافذة البصمة بأندرويد بتشتغل على FragmentActivity بس.
class MainActivity : FlutterFragmentActivity() {
    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        // صوت طلب زبون جديد (order_bell.dart).
        MethodChannel(flutterEngine.dartExecutor.binaryMessenger, "supermarket/sound").setMethodCallHandler { call, result ->
            if (call.method == "ring") {
                RingtoneManager.getRingtone(applicationContext, RingtoneManager.getDefaultUri(RingtoneManager.TYPE_NOTIFICATION))?.play()
                result.success(null)
            } else {
                result.notImplemented()
            }
        }
    }
}
