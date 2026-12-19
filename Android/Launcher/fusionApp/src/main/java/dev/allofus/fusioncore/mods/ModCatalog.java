package dev.allofus.fusioncore.mods;

import android.content.Context;
import android.util.Base64;
import android.util.Log;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.KeyFactory;
import java.security.PublicKey;
import java.security.Signature;
import java.security.spec.X509EncodedKeySpec;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.regex.Pattern;

import dev.allofus.fusioncore.BuildConfig;

/**
 * The list of mods the launcher offers.
 *
 * Two sources are merged by mod id: {@code assets/mods/catalog.json} shipped in the APK (names
 * and file names of the known mods, no download location) and the catalog fetched from
 * {@link #catalogUrl(Context)} (version, download URL, sha256, size). The fetched catalog is
 * kept on disk, so the list still shows its last state offline.
 *
 * A fetched catalog is accepted only with a valid signature ({@code <url>.sig}, base64 of an
 * ECDSA P-256 / SHA-256 signature over the exact bytes) made with the key baked into the build.
 * A build without a key accepts unsigned catalogs only when it is a debug build, so a release
 * built before a key exists simply works from the bundled catalog.
 */
public final class ModCatalog {
    private static final String TAG = "ModCatalog";
    private static final String BUNDLED_ASSET = "mods/catalog.json";
    private static final String CACHE_FILE = "catalog.json";
    private static final String CACHE_SIG_FILE = "catalog.json.sig";
    /** Debug builds read a catalog URL from this file (under the mods directory) when present. */
    private static final String URL_OVERRIDE_FILE = "catalog-url.txt";
    private static final int MAX_CATALOG_BYTES = 256 * 1024;
    private static final int TIMEOUT_MS = 8000;

    private static final Pattern ID = Pattern.compile("[a-z0-9][a-z0-9_-]{0,31}");
    private static final Pattern FILE = Pattern.compile("[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\\.dll");
    private static final Pattern SHA256 = Pattern.compile("[0-9a-f]{64}");

    /** One mod as the launcher shows it. Fields missing from both sources are null / 0. */
    public static final class Entry {
        public final String id;
        public final String name;
        public final String file;
        public final Map<String, String> summary;
        public final String version;
        public final String url;
        public final String sha256;
        public final long size;
        /** Lowest launcher versionCode that can run this build of the mod. */
        public final int minLauncher;

        Entry(String id, String name, String file, Map<String, String> summary, String version,
              String url, String sha256, long size, int minLauncher) {
            this.id = id;
            this.name = name;
            this.file = file;
            this.summary = summary;
            this.version = version;
            this.url = url;
            this.sha256 = sha256;
            this.size = size;
            this.minLauncher = minLauncher;
        }

        /** True when the catalog says where to get this mod and how to check it. */
        public boolean downloadable() {
            return url != null && sha256 != null;
        }

        public boolean launcherTooOld() {
            return minLauncher > BuildConfig.VERSION_CODE;
        }

        public String summaryFor(Locale locale) {
            if (summary.isEmpty()) {
                return "";
            }
            String s = summary.get(locale.getLanguage());
            if (s == null) {
                s = summary.get("en");
            }
            if (s == null) {
                s = summary.values().iterator().next();
            }
            return s;
        }

        Entry overlay(Entry remote) {
            return new Entry(id,
                    remote.name != null ? remote.name : name,
                    remote.file != null ? remote.file : file,
                    remote.summary.isEmpty() ? summary : remote.summary,
                    remote.version, remote.url, remote.sha256, remote.size, remote.minLauncher);
        }
    }

    private final List<Entry> entries;

    private ModCatalog(List<Entry> entries) {
        this.entries = Collections.unmodifiableList(entries);
    }

    public List<Entry> entries() {
        return entries;
    }

    public Entry find(String id) {
        for (Entry e : entries) {
            if (e.id.equals(id)) {
                return e;
            }
        }
        return null;
    }

    public Entry findByFile(String file) {
        for (Entry e : entries) {
            if (file.equals(e.file)) {
                return e;
            }
        }
        return null;
    }

    /** The bundled catalog merged with the last fetched one. Never null; may be empty. */
    public static ModCatalog load(Context context, File modsRoot) {
        Map<String, Entry> merged = new LinkedHashMap<>();
        try (InputStream in = context.getAssets().open(BUNDLED_ASSET)) {
            for (Entry e : parse(readAll(in, MAX_CATALOG_BYTES), false)) {
                merged.put(e.id, e);
            }
        } catch (IOException | JSONException e) {
            Log.e(TAG, "Bundled catalog unreadable", e);
        }
        File cache = new File(modsRoot, CACHE_FILE);
        if (cache.isFile()) {
            try {
                byte[] bytes = readFile(cache);
                byte[] sig = readSignature(new File(modsRoot, CACHE_SIG_FILE));
                if (accepts(bytes, sig)) {
                    for (Entry remote : parse(bytes, true)) {
                        Entry known = merged.get(remote.id);
                        merged.put(remote.id, known != null ? known.overlay(remote) : remote);
                    }
                } else {
                    Log.w(TAG, "Cached catalog no longer verifies; ignoring it");
                }
            } catch (IOException | JSONException e) {
                Log.w(TAG, "Cached catalog unreadable; ignoring it", e);
            }
        }
        List<Entry> list = new ArrayList<>();
        for (Entry e : merged.values()) {
            if (e.file != null) {
                list.add(e);
            }
        }
        return new ModCatalog(list);
    }

    /** Where the catalog is fetched from, or null when this build has none. */
    public static String catalogUrl(File modsRoot) {
        if (BuildConfig.DEBUG) {
            File override = new File(modsRoot, URL_OVERRIDE_FILE);
            if (override.isFile()) {
                try {
                    String url = new String(readFile(override), StandardCharsets.UTF_8).trim();
                    if (!url.isEmpty()) {
                        return url;
                    }
                } catch (IOException e) {
                    Log.w(TAG, "Catalog URL override unreadable", e);
                }
            }
        }
        String url = BuildConfig.CATALOG_URL;
        return url == null || url.isEmpty() ? null : url;
    }

    /**
     * Fetches the catalog and its signature and stores them when they verify.
     * Blocking; call off the main thread. Returns true when the stored catalog changed.
     */
    public static boolean fetch(File modsRoot) {
        String url = catalogUrl(modsRoot);
        if (url == null) {
            return false;
        }
        try {
            byte[] bytes = get(url, MAX_CATALOG_BYTES);
            byte[] sig = null;
            try {
                sig = decodeSignature(get(url + ".sig", 4096));
            } catch (IOException e) {
                Log.i(TAG, "No catalog signature at " + url + ".sig");
            }
            if (!accepts(bytes, sig)) {
                Log.w(TAG, "Fetched catalog rejected: signature missing or invalid");
                return false;
            }
            parse(bytes, true);
            File cache = new File(modsRoot, CACHE_FILE);
            if (cache.isFile() && java.util.Arrays.equals(readFile(cache), bytes)) {
                return false;
            }
            if (!modsRoot.isDirectory() && !modsRoot.mkdirs()) {
                return false;
            }
            File sigFile = new File(modsRoot, CACHE_SIG_FILE);
            if (sig != null) {
                writeAtomically(sigFile, Base64.encode(sig, Base64.NO_WRAP));
            } else if (sigFile.exists() && !sigFile.delete()) {
                Log.w(TAG, "Could not remove the old catalog signature");
            }
            writeAtomically(cache, bytes);
            Log.i(TAG, "Catalog updated from " + url);
            return true;
        } catch (IOException | JSONException e) {
            Log.w(TAG, "Catalog fetch failed: " + e);
            return false;
        }
    }

    private static boolean accepts(byte[] bytes, byte[] sig) {
        String key = BuildConfig.CATALOG_PUBLIC_KEY;
        if (key == null || key.isEmpty()) {
            return BuildConfig.DEBUG;
        }
        if (sig == null) {
            return false;
        }
        // Several keys may be listed (comma-separated): the spare ones let the catalog move to a new
        // signing key without shipping a new launcher.
        for (String one : key.split(",")) {
            if (one.trim().isEmpty()) {
                continue;
            }
            try {
                PublicKey publicKey = KeyFactory.getInstance("EC")
                        .generatePublic(new X509EncodedKeySpec(Base64.decode(one.trim(), Base64.DEFAULT)));
                Signature verifier = Signature.getInstance("SHA256withECDSA");
                verifier.initVerify(publicKey);
                verifier.update(bytes);
                if (verifier.verify(sig)) {
                    return true;
                }
            } catch (Exception e) {
                Log.w(TAG, "Catalog signature check failed", e);
            }
        }
        return false;
    }

    private static List<Entry> parse(byte[] bytes, boolean remote) throws JSONException {
        JSONObject root = new JSONObject(new String(bytes, StandardCharsets.UTF_8));
        JSONArray mods = root.getJSONArray("mods");
        List<Entry> list = new ArrayList<>();
        for (int i = 0; i < mods.length(); i++) {
            JSONObject o = mods.getJSONObject(i);
            String id = o.optString("id", "");
            if (!ID.matcher(id).matches()) {
                Log.w(TAG, "Skipping catalog entry with a bad id: " + id);
                continue;
            }
            String file = o.has("file") ? o.getString("file") : null;
            if (file != null && !FILE.matcher(file).matches()) {
                Log.w(TAG, "Skipping " + id + ": bad file name " + file);
                continue;
            }
            Map<String, String> summary = new LinkedHashMap<>();
            JSONObject s = o.optJSONObject("summary");
            if (s != null) {
                for (java.util.Iterator<String> it = s.keys(); it.hasNext(); ) {
                    String lang = it.next();
                    summary.put(lang, s.getString(lang));
                }
            }
            String version = null;
            String url = null;
            String sha = null;
            long size = 0;
            int minLauncher = 0;
            if (remote) {
                version = o.optString("version", null);
                url = o.optString("url", null);
                sha = o.optString("sha256", "").toLowerCase(Locale.ROOT);
                size = o.optLong("size", 0);
                minLauncher = o.optInt("minLauncher", 0);
                if (version == null || url == null || !SHA256.matcher(sha).matches() || !allowedUrl(url)) {
                    Log.w(TAG, "Catalog entry " + id + " has no usable download; listed without one");
                    version = null;
                    url = null;
                    sha = null;
                    size = 0;
                }
            }
            list.add(new Entry(id, o.has("name") ? o.getString("name") : null, file, summary,
                    version, url, sha, size, minLauncher));
        }
        return list;
    }

    /** Downloads go over https; plain http is only for a debug build talking to a local server. */
    static boolean allowedUrl(String url) {
        String lower = url.toLowerCase(Locale.ROOT);
        return lower.startsWith("https://") || (BuildConfig.DEBUG && lower.startsWith("http://"));
    }

    static byte[] get(String url, int limit) throws IOException {
        if (!allowedUrl(url)) {
            throw new IOException("Refusing non-https URL " + url);
        }
        HttpURLConnection conn = (HttpURLConnection) new URL(url).openConnection();
        conn.setConnectTimeout(TIMEOUT_MS);
        conn.setReadTimeout(TIMEOUT_MS);
        conn.setUseCaches(false);
        try {
            int code = conn.getResponseCode();
            if (code != HttpURLConnection.HTTP_OK) {
                throw new IOException("HTTP " + code + " for " + url);
            }
            try (InputStream in = conn.getInputStream()) {
                return readAll(in, limit);
            }
        } finally {
            conn.disconnect();
        }
    }

    private static byte[] readSignature(File file) throws IOException {
        return file.isFile() ? decodeSignature(readFile(file)) : null;
    }

    private static byte[] decodeSignature(byte[] text) throws IOException {
        try {
            return Base64.decode(new String(text, StandardCharsets.US_ASCII).trim(), Base64.DEFAULT);
        } catch (IllegalArgumentException e) {
            throw new IOException("Signature is not base64", e);
        }
    }

    static byte[] readFile(File file) throws IOException {
        try (InputStream in = new FileInputStream(file)) {
            return readAll(in, MAX_CATALOG_BYTES);
        }
    }

    private static byte[] readAll(InputStream in, int limit) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buffer = new byte[8192];
        int read;
        while ((read = in.read(buffer)) != -1) {
            out.write(buffer, 0, read);
            if (out.size() > limit) {
                throw new IOException("Larger than " + limit + " bytes");
            }
        }
        return out.toByteArray();
    }

    private static void writeAtomically(File target, byte[] bytes) throws IOException {
        File temp = new File(target.getPath() + ".tmp");
        try (FileOutputStream out = new FileOutputStream(temp)) {
            out.write(bytes);
            out.getFD().sync();
        }
        if (!temp.renameTo(target)) {
            temp.delete();
            throw new IOException("Could not move " + temp + " into place");
        }
    }
}
