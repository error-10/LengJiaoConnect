package com.lengjiao.helper;

import android.content.ComponentName;
import android.content.Context;
import android.os.Build;
import android.service.notification.NotificationListenerService;
import android.service.notification.StatusBarNotification;
import android.util.Log;

/**
 * 棱角互联通知监听服务：仅负责通知事件接入与绑定状态跟踪，实际通道与协议逻辑由 HelperCore 单例承载。
 */
public class HelperService extends NotificationListenerService {

    private static final String TAG = "LjcHelper";
    private static volatile boolean bound;

    public static boolean isBound() {
        return bound;
    }

    public static void tryRequestRebind(Context context) {
        if (Build.VERSION.SDK_INT < 24 || context == null) return;
        try {
            requestRebind(new ComponentName(context.getApplicationContext(), HelperService.class));
        } catch (Exception e) {
            Log.w(TAG, "requestRebind failed", e);
        }
    }

    @Override
    public void onCreate() {
        super.onCreate();
        HelperCore.get(getApplicationContext()).ensureStarted();
        Log.i(TAG, "HelperService created");
    }

    @Override
    public void onListenerConnected() {
        super.onListenerConnected();
        bound = true;
        HelperCore core = HelperCore.get(getApplicationContext());
        core.ensureStarted();
        core.sendPermissions();
        Log.i(TAG, "HelperService listener connected");
    }

    @Override
    public void onListenerDisconnected() {
        bound = false;
        super.onListenerDisconnected();
        Log.i(TAG, "HelperService listener disconnected");
    }

    @Override
    public void onNotificationPosted(StatusBarNotification sbn) {
        HelperCore.get(getApplicationContext()).onNotificationPosted(sbn);
    }
}
