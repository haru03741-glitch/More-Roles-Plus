package dev.allofus.fusioncore.bridge;

import android.app.PictureInPictureParams;
import android.os.Build;
import android.os.Bundle;
import android.util.Rational;

/**
 * Stand-in for the game's main activity. It is compiled against stubs, dexed on its own
 * (fusion-bridge.dex) and defined by a loader whose parent is the game class loader, so
 * its superclass chain is the game's real EosUnityPlayerActivity.
 *
 * <p>{@code onCreate} deliberately does not call {@code super.onCreate}: the two inherited
 * implementations are replayed by {@link UnityActivityHost#onCreate} with the one
 * difference that matters, the Context handed to the UnityPlayer constructor.
 *
 * <p>Keeping the game running in the background: the game's UnityPlayer pauses in
 * {@code onPause} unless the activity is in multi-window mode, and in {@code onStop} only when
 * it is. Answering "multi-window" everywhere except inside {@code onStop} therefore leaves the
 * player loop running after the activity leaves the screen. Only while
 * {@link UnityActivityHost#keepRunningInBackground} is true.
 */
public class FusionEosUnityPlayerActivity extends com.innersloth.spacemafia.EosUnityPlayerActivity {
    private boolean inStop;

    @Override
    protected void onCreate(Bundle icicle) {
        UnityActivityHost.onCreate(this, icicle);
    }

    @Override
    public boolean isInMultiWindowMode() {
        return (!inStop && keepRunning()) || super.isInMultiWindowMode();
    }

    /**
     * Leaving for another app while hosting: shrink the game into a picture-in-picture window.
     * The activity stays visible there, so the player keeps its surface and its loop; without a
     * surface the player stops scheduling frames.
     */
    @Override
    protected void onUserLeaveHint() {
        super.onUserLeaveHint();
        if (Build.VERSION.SDK_INT >= 26 && keepRunning() && !isInPictureInPictureMode()) {
            try {
                enterPictureInPictureMode(new PictureInPictureParams.Builder()
                        .setAspectRatio(new Rational(16, 9))
                        .build());
            } catch (RuntimeException e) {
                android.util.Log.w("FusionCore", "keep room: picture-in-picture unavailable", e);
            }
        }
    }

    @Override
    protected void onStop() {
        inStop = true;
        try {
            super.onStop();
        } finally {
            inStop = false;
        }
    }

    private static boolean keepRunning() {
        try {
            return UnityActivityHost.keepRunningInBackground();
        } catch (Throwable t) {
            return false;
        }
    }
}
