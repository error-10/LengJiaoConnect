package com.lengjiao.helper;

import android.content.ClipData;
import android.content.IOnPrimaryClipChangedListener;
import android.os.IBinder;
import android.os.Looper;
import android.os.Process;

import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.io.PrintStream;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;

/**
 * ADB shell (UID 2000) 剪贴板守护进程。
 * 通过 app_process 运行并直连系统 IClipboard，突破 Android 10+ 后台剪贴板限制。
 * 协议：stdin/stdout 按行 UTF-8 JSON（{"t":"ready"} / {"t":"clip","text":"..."}）。
 * 注意：禁止使用 Java Lambda，保持 -bootclasspath android.jar 编译兼容。
 */
public final class ClipBridge {

    private static final String PACKAGE_NAME = "com.android.shell";
    private static final Object CLIP_LOCK = new Object();
    private static final Object OUT_LOCK = new Object();

    private static Object clipboardService;
    private static Method getPrimaryClipMethod;
    private static Method setPrimaryClipMethod;
    private static Method addListenerMethod;
    private static String lastClip = "";
    private static PrintStream out;

    public static void main(String[] args) {
        try {
            out = new PrintStream(System.out, true, "UTF-8");
            Looper.prepareMainLooper();

            initClipboardService();
            boolean listenerOk = registerClipListener();

            // 初始同步一次当前剪贴板快照作为防重复基准
            String initial = readPrimaryClip();
            if (initial != null) {
                synchronized (CLIP_LOCK) {
                    lastClip = initial;
                }
            }

            emitReady(listenerOk);
            startStdinReader();

            if (!listenerOk) {
                startFallbackPoller();
            }

            Looper.loop();
        } catch (Throwable t) {
            emitError(t.toString());
            System.exit(1);
        }
    }

    private static void initClipboardService() throws Exception {
        Class<?> smClass = Class.forName("android.os.ServiceManager");
        Method getService = smClass.getDeclaredMethod("getService", String.class);
        IBinder binder = (IBinder) getService.invoke(null, "clipboard");
        if (binder == null) {
            throw new IllegalStateException("clipboard binder service unavailable");
        }

        Class<?> stubClass = Class.forName("android.content.IClipboard$Stub");
        Method asInterface = stubClass.getDeclaredMethod("asInterface", IBinder.class);
        clipboardService = asInterface.invoke(null, binder);
        if (clipboardService == null) {
            throw new IllegalStateException("IClipboard.Stub.asInterface returned null");
        }

        Method[] methods = clipboardService.getClass().getMethods();
        for (int i = 0; i < methods.length; i++) {
            Method m = methods[i];
            String name = m.getName();
            if ("getPrimaryClip".equals(name) && getPrimaryClipMethod == null) {
                getPrimaryClipMethod = m;
            } else if ("setPrimaryClip".equals(name) && setPrimaryClipMethod == null) {
                setPrimaryClipMethod = m;
            } else if ("addPrimaryClipChangedListener".equals(name) && addListenerMethod == null) {
                addListenerMethod = m;
            }
        }

        if (getPrimaryClipMethod == null || setPrimaryClipMethod == null) {
            throw new IllegalStateException("IClipboard get/set methods not found");
        }
    }

    private static boolean registerClipListener() {
        if (addListenerMethod == null) return false;
        try {
            IOnPrimaryClipChangedListener listener = new IOnPrimaryClipChangedListener.Stub() {
                @Override
                public void dispatchPrimaryClipChanged() {
                    onClipboardChanged();
                }
            };
            Object[] invokeArgs = buildArgs(addListenerMethod.getParameterTypes(), null, listener);
            addListenerMethod.invoke(clipboardService, invokeArgs);
            return true;
        } catch (Throwable t) {
            return false;
        }
    }

    private static void startFallbackPoller() {
        Thread poller = new Thread(new Runnable() {
            @Override
            public void run() {
                while (!Thread.currentThread().isInterrupted()) {
                    try {
                        Thread.sleep(600);
                        onClipboardChanged();
                    } catch (InterruptedException e) {
                        break;
                    } catch (Throwable ignored) {
                    }
                }
            }
        }, "ljc-clip-poll");
        poller.setDaemon(true);
        poller.start();
    }

    private static void onClipboardChanged() {
        String text = readPrimaryClip();
        if (text == null || text.isEmpty()) return;
        synchronized (CLIP_LOCK) {
            if (text.equals(lastClip)) return;
            lastClip = text;
        }
        emitClip(text);
    }

    private static String readPrimaryClip() {
        try {
            Object[] invokeArgs = buildArgs(getPrimaryClipMethod.getParameterTypes(), null, null);
            ClipData clip = (ClipData) getPrimaryClipMethod.invoke(clipboardService, invokeArgs);
            if (clip == null || clip.getItemCount() == 0) return null;
            ClipData.Item item = clip.getItemAt(0);
            CharSequence seq = item.getText();
            if (seq != null && seq.length() > 0) return seq.toString();
            String html = item.getHtmlText();
            if (html != null && !html.isEmpty()) return html;
            if (item.getUri() != null) return item.getUri().toString();
            return null;
        } catch (Throwable t) {
            Throwable cause = t.getCause() != null ? t.getCause() : t;
            emitError("getPrimaryClip: " + cause.getClass().getSimpleName() + ": " + cause.getMessage());
            return null;
        }
    }

    private static void writePrimaryClip(String text) {
        if (text == null) return;
        try {
            synchronized (CLIP_LOCK) {
                lastClip = text;
            }
            ClipData clip = ClipData.newPlainText("lengjiao", text);
            Object[] invokeArgs = buildArgs(setPrimaryClipMethod.getParameterTypes(), clip, null);
            setPrimaryClipMethod.invoke(clipboardService, invokeArgs);
        } catch (Throwable t) {
            Throwable cause = t.getCause() != null ? t.getCause() : t;
            emitError("setPrimaryClip: " + cause.getClass().getSimpleName() + ": " + cause.getMessage());
        }
    }

    /**
     * 按参数类型表自动适配 Android 7–17 各版本 IClipboard 方法签名差异：
     * - 第一个 String 参数为 callingPackage ("com.android.shell")
     * - 后续 String 参数为 attributionTag (null)
     * - int 参数为 userId / deviceId (0)
     * - ClipData / IOnPrimaryClipChangedListener 按需填充
     */
    private static Object[] buildArgs(Class<?>[] paramTypes, ClipData clip, Object listener) {
        Object[] args = new Object[paramTypes.length];
        boolean usedPackage = false;
        for (int i = 0; i < paramTypes.length; i++) {
            Class<?> pt = paramTypes[i];
            if (pt == ClipData.class) {
                args[i] = clip;
            } else if (pt == String.class) {
                if (!usedPackage) {
                    args[i] = PACKAGE_NAME;
                    usedPackage = true;
                } else {
                    args[i] = null;
                }
            } else if (pt == int.class || pt == Integer.class) {
                args[i] = Integer.valueOf(0);
            } else if (pt == boolean.class || pt == Boolean.class) {
                args[i] = Boolean.FALSE;
            } else if (listener != null && pt.isAssignableFrom(listener.getClass())) {
                args[i] = listener;
            } else {
                args[i] = null;
            }
        }
        return args;
    }

    private static void startStdinReader() {
        Thread readerThread = new Thread(new Runnable() {
            @Override
            public void run() {
                try {
                    BufferedReader br = new BufferedReader(
                            new InputStreamReader(System.in, StandardCharsets.UTF_8));
                    String line;
                    while ((line = br.readLine()) != null) {
                        line = line.trim();
                        if (line.isEmpty()) continue;
                        try {
                            JSONObject obj = new JSONObject(line);
                            String t = obj.optString("t", "");
                            if ("clip".equals(t)) {
                                writePrimaryClip(obj.optString("text", ""));
                            } else if ("ping".equals(t)) {
                                emitJson(new JSONObject().put("t", "pong"));
                            }
                        } catch (Throwable ignored) {
                        }
                    }
                } catch (Throwable ignored) {
                } finally {
                    // PC 端断开 stdin 后自动退出守护进程，不留僵尸
                    System.exit(0);
                }
            }
        }, "ljc-clip-in");
        readerThread.setDaemon(true);
        readerThread.start();
    }

    private static void emitReady(boolean eventDriven) {
        try {
            emitJson(new JSONObject()
                    .put("t", "ready")
                    .put("mode", eventDriven ? "event" : "poll")
                    .put("uid", Process.myUid()));
        } catch (Throwable ignored) {
        }
    }

    private static void emitClip(String text) {
        try {
            emitJson(new JSONObject().put("t", "clip").put("text", text));
        } catch (Throwable ignored) {
        }
    }

    private static void emitError(String message) {
        try {
            emitJson(new JSONObject().put("t", "err").put("msg", message));
        } catch (Throwable ignored) {
        }
    }

    private static void emitJson(JSONObject obj) {
        synchronized (OUT_LOCK) {
            if (out != null) {
                out.println(obj.toString());
                out.flush();
            }
        }
    }
}
