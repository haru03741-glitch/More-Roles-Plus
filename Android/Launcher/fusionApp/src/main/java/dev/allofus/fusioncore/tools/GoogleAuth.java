package dev.allofus.fusioncore.tools;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.drawable.Drawable;
import android.net.Uri;
import android.os.FileObserver;
import android.system.Os;
import android.util.Base64;
import android.util.Log;
import androidx.browser.customtabs.CustomTabsIntent;
import androidx.core.content.ContextCompat;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import org.json.JSONObject;

/**
 * Google sign-in for the game hosted by the launcher.
 *
 * <p>The game's own Google sign-in goes through Google Play Games, which only answers the
 * official app. The Among Us account site (accounts.innersloth.com) also signs players in with
 * Google: it finishes on {@code https://accounts.innersloth.com/?store=google&token=<ID token>},
 * where the token is a Google ID token the game accepts as {@code GoogleIdToken}. The page opens
 * in a Custom Tab; its toolbar button hands the current address back to the launcher, which keeps
 * the token (encrypted) and passes it to the game through {@link #TOKEN_ENV}.
 *
 * <p>Google ID tokens last one hour, so a stored token is only handed over while it still has
 * {@link #MIN_SECONDS_LEFT} seconds left; after that the player signs in again with one tap.
 */
public final class GoogleAuth {
    private static final String TAG = "GoogleAuth";

    /** The web client the Among Us account site signs in with. */
    static final String CLIENT_ID = "229679017402-kjalm0imngijq5q4vhesmsvqqgm2h5t7.apps.googleusercontent.com";
    private static final String AUTHORIZE_URL = "https://accounts.google.com/o/oauth2/v2/auth";
    private static final String REDIRECT_URI = "https://accounts.innersloth.com/google";
    private static final String RETURN_HOST = "accounts.innersloth.com";

    /** Environment variable name the game reads (keep in sync with the mod). */
    public static final String TOKEN_ENV = "MRP_GOOGLE_ID_TOKEN";
    public static final String ENCRYPTED_FILE_NAME = "MoreRolesPlus.GoogleIdToken.enc";
    /**
     * Plain copy the running game reads when the player signs in again during play: the game
     * cannot reach the Keystore and its environment is fixed at start. It sits in this app's
     * private data and holds only a token that expires within the hour.
     */
    public static final String LIVE_FILE_NAME = "MoreRolesPlus.GoogleIdToken.live";
    /**
     * The game writes this file into the same directory to ask for a fresh sign-in during play
     * (it cannot call into this app's classes or open links by itself).
     */
    public static final String REQUEST_FILE_NAME = "MoreRolesPlus.GoogleSignIn.request";
    private static FileObserver requestObserver;
    /** A token closer than this to its expiry is not handed to the game. */
    public static final long MIN_SECONDS_LEFT = 600;

    private GoogleAuth() {
    }

    private static File encryptedFile(Context context, String targetPackage) {
        return new File(new File(context.getFilesDir(), targetPackage), ENCRYPTED_FILE_NAME);
    }

    /**
     * Opens the Google sign-in page of the account site. When the page reaches the account
     * site, the toolbar button returns its address to {@code returnActivity}.
     */
    public static void startSignIn(Activity activity, Class<? extends Activity> returnActivity, String buttonLabel, int iconRes) {
        Uri uri = Uri.parse(AUTHORIZE_URL).buildUpon()
                .appendQueryParameter("client_id", CLIENT_ID)
                .appendQueryParameter("redirect_uri", REDIRECT_URI)
                .appendQueryParameter("response_type", "code")
                .appendQueryParameter("scope", "openid profile")
                .appendQueryParameter("prompt", "select_account")
                .build();
        // The tab fills in the page address as the intent data, so the intent must stay mutable.
        Intent back = new Intent(activity, returnActivity);
        PendingIntent pending = PendingIntent.getActivity(activity, 0, back,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_MUTABLE);
        CustomTabsIntent.Builder builder = new CustomTabsIntent.Builder();
        Bitmap icon = toBitmap(activity, iconRes);
        if (icon != null) {
            builder.setActionButton(icon, buttonLabel, pending, true);
        }
        try {
            builder.build().launchUrl(activity, uri);
        } catch (Exception e) {
            Log.e(TAG, "Custom tab unavailable; Google sign-in needs a browser that supports it", e);
        }
    }

    private static Bitmap toBitmap(Context context, int res) {
        Drawable drawable = ContextCompat.getDrawable(context, res);
        if (drawable == null) {
            return null;
        }
        int size = Math.round(24 * context.getResources().getDisplayMetrics().density);
        Bitmap bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888);
        drawable.setBounds(0, 0, size, size);
        drawable.draw(new Canvas(bitmap));
        return bitmap;
    }

    /** Takes the address handed back by the tab. Returns true when a usable token was stored. */
    public static boolean handleReturn(Context context, String targetPackage, Uri uri) {
        if (uri == null || !"https".equals(uri.getScheme()) || !RETURN_HOST.equals(uri.getHost())) {
            Log.w(TAG, "Returned page is not the account site");
            return false;
        }
        String token;
        try {
            if (!"google".equals(uri.getQueryParameter("store"))) {
                Log.w(TAG, "Returned page carries no Google sign-in");
                return false;
            }
            token = uri.getQueryParameter("token");
        } catch (UnsupportedOperationException e) {
            return false;
        }
        if (token == null || secondsLeft(token) < MIN_SECONDS_LEFT) {
            Log.w(TAG, "Returned token is missing, not ours, or about to expire");
            return false;
        }
        return saveToken(context, targetPackage, token);
    }

    /**
     * Seconds until the token expires, or -1 when it is not a Google ID token issued to the
     * account site. The signature is checked by the sign-in service, not here.
     */
    static long secondsLeft(String token) {
        try {
            String[] parts = token.split("\\.");
            if (parts.length != 3) {
                return -1;
            }
            byte[] json = Base64.decode(parts[1], Base64.URL_SAFE | Base64.NO_PADDING | Base64.NO_WRAP);
            JSONObject claims = new JSONObject(new String(json, StandardCharsets.UTF_8));
            String iss = claims.optString("iss");
            if (!"accounts.google.com".equals(iss) && !"https://accounts.google.com".equals(iss)) {
                return -1;
            }
            if (!CLIENT_ID.equals(claims.optString("aud"))) {
                return -1;
            }
            return claims.optLong("exp", 0) - System.currentTimeMillis() / 1000;
        } catch (Exception e) {
            return -1;
        }
    }

    private static boolean saveToken(Context context, String targetPackage, String token) {
        File file = encryptedFile(context, targetPackage);
        File dir = file.getParentFile();
        if (dir != null && !dir.isDirectory() && !dir.mkdirs()) {
            return false;
        }
        File temp = new File(dir, ENCRYPTED_FILE_NAME + ".tmp");
        try (FileOutputStream out = new FileOutputStream(temp)) {
            out.write(TokenCipher.encrypt(token.getBytes(StandardCharsets.UTF_8)));
            out.flush();
            out.getFD().sync();
        } catch (Exception e) {
            Log.e(TAG, "Failed to store the token", e);
            temp.delete();
            return false;
        }
        if (!temp.renameTo(file)) {
            temp.delete();
            return false;
        }
        writeLive(dir, token);
        Log.i(TAG, "Stored Google sign-in (" + secondsLeft(token) + " s left)");
        return true;
    }

    private static void writeLive(File dir, String token) {
        File live = new File(dir, LIVE_FILE_NAME);
        File temp = new File(dir, LIVE_FILE_NAME + ".tmp");
        try (FileOutputStream out = new FileOutputStream(temp)) {
            out.write(token.getBytes(StandardCharsets.UTF_8));
            out.flush();
            out.getFD().sync();
        } catch (IOException e) {
            Log.w(TAG, "Failed to write the copy for the running game", e);
            temp.delete();
            return;
        }
        if (!temp.renameTo(live)) {
            temp.delete();
        }
    }

    private static String loadToken(Context context, String targetPackage) {
        File file = encryptedFile(context, targetPackage);
        if (!file.isFile()) {
            return null;
        }
        try {
            String token = new String(TokenCipher.decrypt(Files.readAllBytes(file.toPath())), StandardCharsets.UTF_8).trim();
            if (token.isEmpty()) {
                throw new IOException("empty token");
            }
            return token;
        } catch (Exception e) {
            Log.w(TAG, "Stored Google sign-in could not be read (" + e.getClass().getSimpleName() + ")");
            signOut(context, targetPackage);
            return null;
        }
    }

    /** Returned by {@link #storedSecondsLeft} when no sign-in is stored. */
    public static final long NONE = Long.MIN_VALUE;

    /** Seconds the stored sign-in stays usable for (negative once expired), or {@link #NONE}. */
    public static long storedSecondsLeft(Context context, String targetPackage) {
        String token = loadToken(context, targetPackage);
        return token == null ? NONE : secondsLeft(token);
    }

    /** True when a stored sign-in has enough time left to be handed to the game. */
    public static boolean isFresh(Context context, String targetPackage) {
        return storedSecondsLeft(context, targetPackage) >= MIN_SECONDS_LEFT;
    }

    /**
     * Makes a fresh stored token visible to the game as {@link #TOKEN_ENV}. Must run in the
     * process that will host the game, before the runtime starts.
     */
    public static boolean exportToEnvironment(Context context, String targetPackage) {
        String token = loadToken(context, targetPackage);
        try {
            if (token == null || secondsLeft(token) < MIN_SECONDS_LEFT) {
                Os.unsetenv(TOKEN_ENV);
                return false;
            }
            Os.setenv(TOKEN_ENV, token, true);
            Log.i(TAG, "Google sign-in exported to the game environment");
            return true;
        } catch (Exception e) {
            Log.e(TAG, "Failed to set the game environment", e);
            return false;
        }
    }

    /**
     * Watches for the game's sign-in request and opens {@code startActivity} when it appears.
     * Runs in the process that hosts the game; the observer lives as long as the process.
     */
    @SuppressWarnings("deprecation")
    public static synchronized void watchRequests(Context context, String targetPackage, Class<? extends Activity> startActivity) {
        if (requestObserver != null) {
            return;
        }
        File dir = encryptedFile(context, targetPackage).getParentFile();
        if (dir == null || (!dir.isDirectory() && !dir.mkdirs())) {
            return;
        }
        Context app = context.getApplicationContext();
        new File(dir, REQUEST_FILE_NAME).delete();
        requestObserver = new FileObserver(dir.getAbsolutePath(), FileObserver.CLOSE_WRITE | FileObserver.MOVED_TO) {
            @Override
            public void onEvent(int event, String path) {
                if (!REQUEST_FILE_NAME.equals(path) || !new File(dir, REQUEST_FILE_NAME).delete()) {
                    return;
                }
                Log.i(TAG, "The game asked for a fresh Google sign-in");
                Intent intent = new Intent(app, startActivity);
                intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                try {
                    app.startActivity(intent);
                } catch (Exception e) {
                    Log.e(TAG, "Could not open the sign-in page for the game", e);
                }
            }
        };
        requestObserver.startWatching();
    }

    public static void signOut(Context context, String targetPackage) {
        encryptedFile(context, targetPackage).delete();
        new File(encryptedFile(context, targetPackage).getParentFile(), LIVE_FILE_NAME).delete();
        try {
            Os.unsetenv(TOKEN_ENV);
        } catch (Exception ignored) {
        }
    }
}
