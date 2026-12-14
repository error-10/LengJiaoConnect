package android.content;

import android.os.Binder;
import android.os.IBinder;
import android.os.IInterface;

/**
 * Compile-only stub for Android's hidden IOnPrimaryClipChangedListener.
 * Never packaged into classes.dex; resolved from framework.jar at runtime.
 */
public interface IOnPrimaryClipChangedListener extends IInterface {
    void dispatchPrimaryClipChanged();

    abstract class Stub extends Binder implements IOnPrimaryClipChangedListener {
        public Stub() {
        }

        @Override
        public IBinder asBinder() {
            return this;
        }
    }
}
