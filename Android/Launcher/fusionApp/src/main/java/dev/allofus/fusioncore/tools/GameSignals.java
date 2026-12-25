package dev.allofus.fusioncore.tools;

import android.os.FileObserver;

import java.io.File;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * Files the running game leaves in the launcher's private directory to ask for something (it cannot
 * call into this app's classes).
 *
 * <p>One observer serves every file: Android keeps a single watch per directory, so a second
 * {@link FileObserver} on the same directory silently takes the first one's events away.
 */
public final class GameSignals {
    private static final int EVENTS = FileObserver.CLOSE_WRITE | FileObserver.MOVED_TO | FileObserver.DELETE | FileObserver.MOVED_FROM;
    private static final Map<String, Runnable> HANDLERS = new ConcurrentHashMap<>();
    private static File watched;
    private static FileObserver observer;

    private GameSignals() {
    }

    /**
     * Runs {@code onChange} (on the observer's thread) whenever {@code name} appears in, or
     * disappears from, {@code dir}. A file left by a previous run is deleted first. Every caller
     * passes the same directory; the watch lives as long as the process.
     */
    @SuppressWarnings("deprecation")
    public static synchronized void watch(File dir, String name, Runnable onChange) {
        if (dir == null || (!dir.isDirectory() && !dir.mkdirs())) {
            return;
        }
        if (watched != null && !watched.equals(dir)) {
            throw new IllegalArgumentException("Already watching " + watched);
        }
        if (HANDLERS.containsKey(name)) {
            return;
        }
        new File(dir, name).delete();
        HANDLERS.put(name, onChange);
        if (observer != null) {
            return;
        }
        watched = dir;
        observer = new FileObserver(dir.getAbsolutePath(), EVENTS) {
            @Override
            public void onEvent(int event, String path) {
                Runnable handler = path == null ? null : HANDLERS.get(path);
                if (handler != null) {
                    handler.run();
                }
            }
        };
        observer.startWatching();
    }
}
