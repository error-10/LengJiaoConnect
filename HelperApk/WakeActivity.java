package com.lengjiao.helper;

import android.app.Activity;
import android.os.Bundle;
import android.util.Log;

/**
 * 透明无图标唤醒入口：PC 端通过 `adb shell am start -n com.lengjiao.helper/.WakeActivity`
 * 解除新装应用的 STOPPED 冻结态，拉起进程级 HelperCore Socket 服务并请求系统重新绑定通知监听。
 */
public class WakeActivity extends Activity {

    private static final String TAG = "LjcHelper";

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        try {
            HelperCore.get(getApplicationContext()).ensureStarted();
            HelperService.tryRequestRebind(getApplicationContext());
            Log.i(TAG, "WakeActivity woke HelperCore and requested rebind");
        } catch (Exception e) {
            Log.w(TAG, "WakeActivity error", e);
        }
        finish();
        overridePendingTransition(0, 0);
    }
}
