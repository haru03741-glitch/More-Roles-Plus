package dev.allofus.fusioncore;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.os.Build;
import android.os.FileObserver;
import android.os.IBinder;
import android.util.Log;

import java.io.File;

import dev.allofus.fusioncore.bridge.UnityActivityHost;

/**
 * Keeps a phone host's room alive while the host is in another app (pasting the room code into a
 * chat app, answering a message).
 *
 * <p>Two things stop a backgrounded game from serving its room: the game's UnityPlayer pauses its
 * loop when the activity leaves the screen (players who join or act get no answer from the host),
 * and Android may freeze or kill a background process. While the mod says it hosts a room, the
 * bridge activity keeps the loop running ({@link UnityActivityHost#setKeepRunning}) and this
 * foreground service keeps the process in the foreground state.
 *
 * <p>The mod cannot call into this app, so it writes {@link #MARKER_NAME} into the launcher's
 * private directory (FUSION_APP_DATA_DIR) while it hosts and deletes it when it stops.
 */
public final class HostKeepAlive {
    private static final String TAG = "FusionCore";
    /** Written by the mod while it hosts an online room (keep in sync with the mods). */
    public static final String MARKER_NAME = "OpenHost.KeepRoom";
    private static final String CHANNEL = "openhost_keep_room";
    private static final int NOTIFICATION_ID = 42;

    private static FileObserver observer;
    private static boolean on;

    private HostKeepAlive() {
    }

    /** Starts watching for the mod's marker. Runs in the process that hosts the game. */
    @SuppressWarnings("deprecation")
    public static synchronized void watch(Context context, File dir) {
        if (observer != null || dir == null) {
            return;
        }
        if (!dir.isDirectory() && !dir.mkdirs()) {
            return;
        }
        Context app = context.getApplicationContext();
        new File(dir, MARKER_NAME).delete(); // a marker left by a previous run is stale
        observer = new FileObserver(dir.getAbsolutePath(),
                FileObserver.CLOSE_WRITE | FileObserver.MOVED_TO | FileObserver.DELETE | FileObserver.MOVED_FROM) {
            @Override
            public void onEvent(int event, String path) {
                if (MARKER_NAME.equals(path)) {
                    apply(app, new File(dir, MARKER_NAME).isFile());
                }
            }
        };
        observer.startWatching();
    }

    private static synchronized void apply(Context app, boolean want) {
        if (want == on) {
            return;
        }
        on = want;
        UnityActivityHost.setKeepRunning(want);
        Intent svc = new Intent(app, KeepRoomService.class);
        try {
            if (want) {
                if (Build.VERSION.SDK_INT >= 26) app.startForegroundService(svc);
                else app.startService(svc);
            } else {
                app.stopService(svc);
            }
            Log.i(TAG, "keep room: " + (want ? "on" : "off"));
        } catch (RuntimeException e) {
            // Android 12+ refuses to start a foreground service from the background; the loop
            // still keeps running, only the process protection is missing.
            Log.w(TAG, "keep room: service " + (want ? "start" : "stop") + " failed", e);
        }
    }

    /** The foreground service that holds the game process in the foreground state. */
    public static class KeepRoomService extends Service {
        @Override
        public int onStartCommand(Intent intent, int flags, int startId) {
            NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
            if (Build.VERSION.SDK_INT >= 26 && nm.getNotificationChannel(CHANNEL) == null) {
                nm.createNotificationChannel(new NotificationChannel(CHANNEL, getString(R.string.keep_room_channel),
                        NotificationManager.IMPORTANCE_LOW));
            }
            // Tapping the notification brings the game back (same as the recents card).
            Intent game = new Intent(this, StubActivity.class)
                    .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
            PendingIntent open = PendingIntent.getActivity(this, 0, game,
                    PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
            Notification.Builder b = Build.VERSION.SDK_INT >= 26 ? new Notification.Builder(this, CHANNEL) : new Notification.Builder(this);
            Notification n = b.setSmallIcon(android.R.drawable.stat_notify_sync)
                    .setContentTitle(getString(R.string.keep_room_title))
                    .setContentText(getString(R.string.keep_room_text))
                    .setContentIntent(open)
                    .setOngoing(true)
                    .build();
            try {
                if (Build.VERSION.SDK_INT >= 34) startForeground(NOTIFICATION_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
                else startForeground(NOTIFICATION_ID, n);
            } catch (RuntimeException e) {
                Log.w(TAG, "keep room: foreground", e);
                stopSelf();
            }
            return START_NOT_STICKY;
        }

        @Override
        public void onTaskRemoved(Intent rootIntent) {
            // The player closed the game from recents: nothing left to keep.
            stopSelf();
        }

        @Override
        public void onDestroy() {
            if (Build.VERSION.SDK_INT >= 24) stopForeground(STOP_FOREGROUND_REMOVE);
            super.onDestroy();
        }

        @Override
        public IBinder onBind(Intent intent) {
            return null;
        }
    }
}
