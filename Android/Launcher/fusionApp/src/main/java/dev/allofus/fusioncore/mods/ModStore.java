package dev.allofus.fusioncore.mods;

import android.content.Context;
import android.content.SharedPreferences;
import android.content.res.AssetManager;
import android.util.Log;

import java.io.BufferedInputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.Properties;

import dev.allofus.fusioncore.tools.Utilities;

/**
 * Keeps every mod the player has, and puts exactly the chosen one into BepInEx/plugins.
 *
 * Each mod has {@code <game data>/mods/<id>/installed.properties} (version, sha256, size,
 * source) and one copy of its DLL: in mods/<id>/ while it waits, in BepInEx/plugins/ while it is
 * the chosen one. The BepInEx runtime, the interop assemblies and the .NET runtime are shared;
 * only plugins/ changes when the player switches mods. Plugin config files
 * are named after each plugin, so they sit side by side in BepInEx/config.
 *
 * The DLL a mod build carries in the APK ({@code assets/plugins/<file>} with its
 * {@code .properties}) seeds that mod's store, so a launcher with a bundled mod starts offline.
 */
public final class ModStore {
    private static final String TAG = "ModStore";
    private static final String PREFS = "mod_store";
    private static final String PREF_SELECTED = "selected";
    /** The mod chosen when the player never picked one: the one this launcher has always carried. */
    public static final String DEFAULT_MOD = "mrp";

    private static final String BUNDLED_DIR = "plugins";
    private static final String INSTALLED = "installed.properties";
    private static final String BUNDLED_SEEN = "bundled.properties";
    /** Marker next to BepInEx/ recording what was last put into plugins/ (same name as before). */
    private static final String MARKER_SUFFIX = ".installed.properties";
    private static final String KEY_SHA256 = "sha256";
    private static final String KEY_VERSION = "version";
    private static final String KEY_SIZE = "size";
    private static final String KEY_SOURCE = "source";

    /** The mod the process runs, once Bootstrap has put one in place. */
    private static volatile String sActiveMod;

    private ModStore() {
    }

    public static File modsRoot(String targetPackage) {
        return new File(Utilities.getExternalFusionCoreDirectory(targetPackage), "mods");
    }

    public static String selected(Context context) {
        return prefs(context).getString(PREF_SELECTED, DEFAULT_MOD);
    }

    public static void select(Context context, String id) {
        prefs(context).edit().putString(PREF_SELECTED, id).apply();
    }

    public static String activeMod() {
        return sActiveMod;
    }

    private static SharedPreferences prefs(Context context) {
        return context.getApplicationContext().getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }

    /** What the store holds for one mod. */
    public static final class Installed {
        public final String version;
        public final String sha256;
        public final String source;

        Installed(String version, String sha256, String source) {
            this.version = version;
            this.sha256 = sha256;
            this.source = source;
        }
    }

    /** BepInEx/ sits next to mods/ in the game's data directory. */
    private static File bepInExOf(File modsRoot) {
        return new File(modsRoot.getParentFile(), "BepInEx");
    }

    private static File storedDll(File modsRoot, ModCatalog.Entry entry) {
        return new File(new File(modsRoot, entry.id), entry.file);
    }

    private static File placedDll(File modsRoot, ModCatalog.Entry entry) {
        return new File(new File(bepInExOf(modsRoot), "plugins"), entry.file);
    }

    private static File marker(File modsRoot, ModCatalog.Entry entry) {
        return new File(bepInExOf(modsRoot), entry.file + MARKER_SUFFIX);
    }

    /** True when plugins/ holds the build the store records for this mod. */
    private static boolean placedMatches(File modsRoot, ModCatalog.Entry entry, String sha) {
        Properties placed = readFileProperties(marker(modsRoot, entry));
        return placedDll(modsRoot, entry).isFile() && placed != null
                && sha.equals(placed.getProperty(KEY_SHA256, "").trim().toLowerCase());
    }

    /**
     * What the player has for one mod. The DLL is in exactly one place: mods/<id>/ while the mod
     * waits, or plugins/ while it is the active one (then the plugins/ marker names the build).
     */
    public static Installed installed(File modsRoot, ModCatalog.Entry entry) {
        Properties p = readFileProperties(new File(new File(modsRoot, entry.id), INSTALLED));
        if (p == null) {
            return null;
        }
        String sha = p.getProperty(KEY_SHA256, "").trim().toLowerCase();
        if (sha.isEmpty()) {
            return null;
        }
        if (!storedDll(modsRoot, entry).isFile() && !placedMatches(modsRoot, entry, sha)) {
            return null;
        }
        return new Installed(p.getProperty(KEY_VERSION, "").trim(), sha, p.getProperty(KEY_SOURCE, ""));
    }

    /** Version of the DLL this APK carries for the entry, or null. */
    public static String bundledVersion(Context context, ModCatalog.Entry entry) {
        Properties p = readAssetProperties(context.getAssets(), BUNDLED_DIR + "/" + entry.file + ".properties");
        return p == null ? null : p.getProperty(KEY_VERSION);
    }

    /** True when the player can start this mod without downloading anything. */
    public static boolean available(Context context, File modsRoot, ModCatalog.Entry entry) {
        return installed(modsRoot, entry) != null || bundledVersion(context, entry) != null;
    }

    /** True when the catalog offers a build newer than the one the player has. */
    public static boolean updateAvailable(Context context, File modsRoot, ModCatalog.Entry entry) {
        if (!entry.downloadable() || entry.launcherTooOld()) {
            return false;
        }
        Installed have = installed(modsRoot, entry);
        String haveVersion = have != null ? have.version : bundledVersion(context, entry);
        if (haveVersion == null) {
            return false;
        }
        return Versions.compare(entry.version, haveVersion) > 0;
    }

    /**
     * Extracts the APK's bundled DLL into the store the first time this APK build is seen, unless
     * the player already has a newer build (a download). Blocking.
     */
    public static void seedBundled(Context context, File modsRoot, ModCatalog.Entry entry) {
        AssetManager assets = context.getAssets();
        Properties bundled = readAssetProperties(assets, BUNDLED_DIR + "/" + entry.file + ".properties");
        if (bundled == null) {
            return;
        }
        String sha = bundled.getProperty(KEY_SHA256, "").trim().toLowerCase();
        String version = bundled.getProperty(KEY_VERSION, "").trim();
        if (sha.isEmpty()) {
            Log.w(TAG, "Bundled " + entry.file + " has no sha256; not seeding");
            return;
        }
        File dir = new File(modsRoot, entry.id);
        File seen = new File(dir, BUNDLED_SEEN);
        Properties seenProps = readFileProperties(seen);
        Installed have = installed(modsRoot, entry);
        boolean newBundle = seenProps == null || !sha.equals(seenProps.getProperty(KEY_SHA256, ""));
        if (have != null && (!newBundle || sha.equals(have.sha256) || Versions.compare(version, have.version) < 0)) {
            return;
        }
        if (!dir.isDirectory() && !dir.mkdirs()) {
            Log.e(TAG, "Failed to create " + dir);
            return;
        }
        if (placedMatches(modsRoot, entry, sha)) {
            // An earlier launcher extracted this same build straight into plugins/: record it
            // where it is instead of extracting the DLL a second time.
            long size = placedDll(modsRoot, entry).length();
            writeRecord(new File(dir, INSTALLED), sha, version, size, "bundled");
            writeRecord(seen, sha, version, size, "bundled");
            Log.i(TAG, "Recorded " + entry.id + " " + version + " already in plugins/");
            return;
        }
        File target = storedDll(modsRoot, entry);
        File temp = new File(dir, entry.file + ".part");
        deleteQuietly(temp);
        long copied;
        try (InputStream in = new BufferedInputStream(assets.open(BUNDLED_DIR + "/" + entry.file));
             FileOutputStream out = new FileOutputStream(temp)) {
            copied = copy(in, out);
            out.getFD().sync();
        } catch (IOException e) {
            Log.e(TAG, "Failed to extract bundled " + entry.file, e);
            deleteQuietly(temp);
            return;
        }
        if (!temp.renameTo(target)) {
            Log.e(TAG, "Failed to move bundled " + entry.file + " into the store");
            deleteQuietly(temp);
            return;
        }
        writeRecord(new File(dir, INSTALLED), sha, version, copied, "bundled");
        writeRecord(seen, sha, version, copied, "bundled");
        Log.i(TAG, "Seeded " + entry.id + " " + version + " from the APK (" + copied + " bytes)");
    }

    /** Records a downloaded DLL that already sits at {@code mods/<id>/<file>}. */
    static void recordDownload(File modsRoot, ModCatalog.Entry entry, long size) {
        writeRecord(new File(new File(modsRoot, entry.id), INSTALLED), entry.sha256, entry.version, size, "download");
    }

    /**
     * Makes plugins/ hold the selected mod and no other mod from the catalog. The DLLs are moved
     * (rename within the app's storage), never copied, so a mod of a few hundred megabytes is
     * stored once and a switch takes no time. Files that belong to no catalog entry are left
     * alone. Returns false when the selected mod could not be put in place. Blocking.
     */
    public static boolean activate(Context context, File modsRoot, File bepInExDir, ModCatalog catalog, String selectedId) {
        File pluginsDir = new File(bepInExDir, "plugins");
        ModCatalog.Entry chosen = catalog.find(selectedId);
        for (ModCatalog.Entry other : catalog.entries()) {
            if (other == chosen || (chosen != null && other.file.equals(chosen.file))) {
                continue;
            }
            putAway(modsRoot, other);
        }
        if (chosen == null) {
            Log.e(TAG, "Selected mod " + selectedId + " is not in the catalog");
            return false;
        }
        seedBundled(context, modsRoot, chosen);
        Installed have = installed(modsRoot, chosen);
        if (have == null) {
            Log.e(TAG, chosen.id + " is not installed");
            return false;
        }
        File stored = storedDll(modsRoot, chosen);
        File target = placedDll(modsRoot, chosen);
        if (!stored.isFile() && placedMatches(modsRoot, chosen, have.sha256)) {
            // Same build as last time (or a DLL pushed by hand over it): leave plugins/ as it is.
            Log.i(TAG, chosen.id + " " + have.version + " already in plugins/");
            sActiveMod = chosen.id;
            return true;
        }
        if (!pluginsDir.isDirectory() && !pluginsDir.mkdirs()) {
            Log.e(TAG, "Failed to create " + pluginsDir);
            return false;
        }
        long size = stored.length();
        // rename(2) replaces an older build in plugins/ atomically.
        if (!stored.renameTo(target)) {
            Log.e(TAG, "Failed to move " + stored + " into plugins/");
            return false;
        }
        writeRecord(marker(modsRoot, chosen), have.sha256, have.version, size, have.source);
        Log.i(TAG, "Put " + chosen.id + " " + have.version + " into plugins/ (" + have.source + ")");
        sActiveMod = chosen.id;
        return true;
    }

    /** Moves a mod that is not chosen out of plugins/ back to its store directory. */
    private static void putAway(File modsRoot, ModCatalog.Entry entry) {
        File placed = placedDll(modsRoot, entry);
        File mark = marker(modsRoot, entry);
        if (!placed.exists()) {
            deleteQuietly(mark);
            return;
        }
        Properties record = readFileProperties(new File(new File(modsRoot, entry.id), INSTALLED));
        String sha = record == null ? "" : record.getProperty(KEY_SHA256, "").trim().toLowerCase();
        File stored = storedDll(modsRoot, entry);
        if (!sha.isEmpty() && !stored.exists() && placedMatches(modsRoot, entry, sha)) {
            File dir = stored.getParentFile();
            if ((dir.isDirectory() || dir.mkdirs()) && placed.renameTo(stored)) {
                deleteQuietly(mark);
                Log.i(TAG, "Moved " + entry.id + " out of plugins/");
                return;
            }
        }
        // Not a build the store knows (or the store already has its own copy): just remove it.
        Log.i(TAG, "Taking " + entry.id + " out of plugins/");
        deleteQuietly(placed);
        deleteQuietly(mark);
    }

    private static void writeRecord(File file, String sha, String version, long size, String source) {
        Properties record = new Properties();
        record.setProperty(KEY_SHA256, sha);
        record.setProperty(KEY_VERSION, version);
        record.setProperty(KEY_SIZE, Long.toString(size));
        record.setProperty(KEY_SOURCE, source);
        File temp = new File(file.getPath() + ".tmp");
        try (FileOutputStream out = new FileOutputStream(temp)) {
            record.store(out, "written by the launcher");
            out.getFD().sync();
        } catch (IOException e) {
            Log.w(TAG, "Failed to write " + file, e);
            deleteQuietly(temp);
            return;
        }
        if (!temp.renameTo(file)) {
            Log.w(TAG, "Failed to move " + temp + " into place");
            deleteQuietly(temp);
        }
    }

    static Properties readFileProperties(File file) {
        if (!file.isFile()) {
            return null;
        }
        try (InputStream in = new FileInputStream(file)) {
            return load(in);
        } catch (IOException e) {
            Log.w(TAG, "Failed to read " + file, e);
            return null;
        }
    }

    private static Properties readAssetProperties(AssetManager assets, String path) {
        try (InputStream in = assets.open(path)) {
            return load(in);
        } catch (FileNotFoundException e) {
            return null;
        } catch (IOException e) {
            Log.w(TAG, "Failed to read " + path, e);
            return null;
        }
    }

    private static Properties load(InputStream in) throws IOException {
        Properties properties = new Properties();
        properties.load(new InputStreamReader(in, StandardCharsets.UTF_8));
        return properties;
    }

    static long copy(InputStream in, OutputStream out) throws IOException {
        byte[] buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = in.read(buffer)) != -1) {
            out.write(buffer, 0, read);
            total += read;
        }
        out.flush();
        return total;
    }

    static void deleteQuietly(File file) {
        if (file.exists() && !file.delete()) {
            Log.w(TAG, "Failed to delete " + file);
        }
    }
}
