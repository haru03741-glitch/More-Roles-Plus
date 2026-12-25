package dev.allofus.fusioncore.tools;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.drawable.Drawable;
import android.net.Uri;
import android.system.Os;
import android.util.Base64;
import android.util.Log;
import androidx.browser.customtabs.CustomTabsIntent;
import androidx.core.content.ContextCompat;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.UUID;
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
 * {@link #MIN_SECONDS_LEFT} seconds left. When the player lets this app open the account site's
 * links ({@link #canReturnByItself}), Google's answer comes straight to {@code GoogleLinkActivity}:
 * no return button, and a sign-in that is about to expire is renewed without any tap
 * ({@code prompt=none}: Google answers at once from the browser's own session, or refuses).
 */
public final class GoogleAuth {
    private static final String TAG = "GoogleAuth";

    /** The web client the Among Us account site signs in with. */
    static final String CLIENT_ID = "229679017402-kjalm0imngijq5q4vhesmsvqqgm2h5t7.apps.googleusercontent.com";
    private static final String AUTHORIZE_URL = "https://accounts.google.com/o/oauth2/v2/auth";
    private static final String REDIRECT_URI = "https://accounts.innersloth.com/google";
    private static final String RETURN_HOST = "accounts.innersloth.com";
    private static final String RETURN_PATH = "/google";

    /** How a sign-in may behave when Google cannot answer without the player. */
    public enum Mode {
        /** Show the account chooser. */
        ASK,
        /** Renew without a tap, and show the account chooser only when Google refuses. */
        QUIET_THEN_ASK,
        /** Renew without a tap or not at all (nobody pressed anything). */
        QUIET
    }

    /** The sign-in an answer belongs to. */
    public static final class Request {
        public final Mode mode;
        final boolean retried;

        Request(Mode mode, boolean retried) {
            this.mode = mode;
            this.retried = retried;
        }
    }

    private static final String PREFS = "google_auth";
    private static final String PREF_STATE = "state";
    private static final String PREF_MODE = "mode";
    private static final String PREF_RETRIED = "retried";
    private static final String PREF_STARTED = "started";
    /** An answer that takes longer than this is not matched to the request any more. */
    private static final long ANSWER_WINDOW_MS = 15 * 60 * 1000L;
    private static final int MAX_REDIRECTS = 4;
    /** Tells the game that a renewal needs no tap (keep in sync with the mod). */
    public static final String AUTO_ENV = "MRP_GOOGLE_AUTO";
    /** Content of the request file when the game asks by itself rather than for a tap. */
    private static final String REQUEST_QUIET = "auto";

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
    /** Set on the activity that serves the request when the game asked by itself. */
    public static final String EXTRA_QUIET = "quiet";
    /** A token closer than this to its expiry is not handed to the game. */
    public static final long MIN_SECONDS_LEFT = 600;

    private GoogleAuth() {
    }

    private static File encryptedFile(Context context, String targetPackage) {
        return new File(new File(context.getFilesDir(), targetPackage), ENCRYPTED_FILE_NAME);
    }

    /** True when the account site's sign-in address opens in this app instead of the browser. */
    public static boolean canReturnByItself(Context context) {
        Intent link = new Intent(Intent.ACTION_VIEW, Uri.parse(REDIRECT_URI)).addCategory(Intent.CATEGORY_BROWSABLE);
        ResolveInfo info = context.getPackageManager().resolveActivity(link, PackageManager.MATCH_DEFAULT_ONLY);
        return info != null && info.activityInfo != null && context.getPackageName().equals(info.activityInfo.packageName);
    }

    /**
     * Opens the Google sign-in page of the account site. The answer reaches {@code
     * GoogleLinkActivity} by itself when {@link #canReturnByItself}; otherwise the toolbar button
     * returns the account site's address to {@code returnActivity}. Returns false when nothing was
     * opened.
     */
    public static boolean startSignIn(Activity activity, String targetPackage, Mode mode, Class<? extends Activity> returnActivity, String buttonLabel, int iconRes) {
        String account = null;
        if (mode != Mode.ASK) {
            account = canReturnByItself(activity) ? storedAccount(activity, targetPackage) : null;
            if (account == null) {
                if (mode == Mode.QUIET) {
                    return false;
                }
                mode = Mode.ASK;
            }
        }
        return open(activity, mode, false, "login_hint", account, returnActivity, buttonLabel, iconRes);
    }

    /**
     * Asks Google once more for the account that just answered, without a tap: the account site
     * now and then fails to turn an answer into a sign-in, and an answer works only once.
     * Returns false when this was the second try already or Google itself had refused.
     */
    public static boolean retry(Activity activity, Request request, Uri answer, Class<? extends Activity> returnActivity, String buttonLabel, int iconRes) {
        String account = answer.getQueryParameter("authuser");
        if (request.retried || account == null || answer.getQueryParameter("code") == null) {
            return false;
        }
        Log.i(TAG, "Asking Google once more");
        return open(activity, request.mode, true, "authuser", account, returnActivity, buttonLabel, iconRes);
    }

    /** Opens the page; with an account no chooser is shown, and Google answers or refuses at once. */
    private static boolean open(Activity activity, Mode mode, boolean retried, String accountKey, String account,
                                Class<? extends Activity> returnActivity, String buttonLabel, int iconRes) {
        String state = UUID.randomUUID().toString();
        activity.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
                .putString(PREF_STATE, state)
                .putString(PREF_MODE, mode.name())
                .putBoolean(PREF_RETRIED, retried)
                .putLong(PREF_STARTED, System.currentTimeMillis())
                .apply();
        Uri.Builder page = Uri.parse(AUTHORIZE_URL).buildUpon()
                .appendQueryParameter("client_id", CLIENT_ID)
                .appendQueryParameter("redirect_uri", REDIRECT_URI)
                .appendQueryParameter("response_type", "code")
                .appendQueryParameter("scope", "openid profile")
                .appendQueryParameter("state", state)
                .appendQueryParameter("prompt", account == null ? "select_account" : "none");
        if (account != null) {
            page.appendQueryParameter(accountKey, account);
        }
        Uri uri = page.build();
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
            return true;
        } catch (Exception e) {
            Log.e(TAG, "Custom tab unavailable; Google sign-in needs a browser that supports it", e);
            return false;
        }
    }

    /** True for the address Google sends the browser to after a sign-in. */
    public static boolean isAnswer(Uri uri) {
        return uri != null && "https".equals(uri.getScheme()) && RETURN_HOST.equals(uri.getHost()) && RETURN_PATH.equals(uri.getPath());
    }

    /**
     * The sign-in this answer belongs to, or null when this app did not ask for it
     * (the player signing in to the account site in the browser). Each request matches once.
     */
    public static Request takeRequest(Context context, Uri answer) {
        SharedPreferences prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        String state = prefs.getString(PREF_STATE, null);
        long age = System.currentTimeMillis() - prefs.getLong(PREF_STARTED, 0);
        if (state == null || age < 0 || age > ANSWER_WINDOW_MS || !state.equals(answer.getQueryParameter("state"))) {
            return null;
        }
        Request request = new Request(Mode.valueOf(prefs.getString(PREF_MODE, Mode.ASK.name())), prefs.getBoolean(PREF_RETRIED, false));
        prefs.edit().clear().apply();
        return request;
    }

    /**
     * Lets the account site turn Google's answer into the token, exactly as the browser would
     * have, and stores it. Uses the network: not for the main thread.
     */
    public static boolean redeem(Context context, String targetPackage, Uri answer) {
        if (!isAnswer(answer) || answer.getQueryParameter("code") == null) {
            Log.w(TAG, "Google gave no sign-in: " + answer.getQueryParameter("error"));
            return false;
        }
        Uri page = answer;
        for (int hop = 0; hop < MAX_REDIRECTS; hop++) {
            HttpURLConnection connection = null;
            try {
                connection = (HttpURLConnection) new URL(page.toString()).openConnection();
                connection.setInstanceFollowRedirects(false);
                connection.setConnectTimeout(10000);
                connection.setReadTimeout(15000);
                int status = connection.getResponseCode();
                String location = connection.getHeaderField("Location");
                if (location == null) {
                    Log.w(TAG, "The account site answered " + status + " at " + page.getPath() + " without a sign-in");
                    return false;
                }
                page = Uri.parse(new URL(connection.getURL(), location).toString());
            } catch (IOException e) {
                Log.w(TAG, "The account site could not be reached (" + e.getClass().getSimpleName() + ")");
                return false;
            } finally {
                if (connection != null) {
                    connection.disconnect();
                }
            }
            // Names only: the values are the sign-in itself.
            Log.i(TAG, "The account site leads to " + page.getHost() + page.getPath() + " " + page.getQueryParameterNames());
            if (!"https".equals(page.getScheme()) || !RETURN_HOST.equals(page.getHost())) {
                return false;
            }
            if (page.getQueryParameter("token") != null) {
                return handleReturn(context, targetPackage, page);
            }
        }
        return false;
    }

    /** Google's id of the account signed in last, or null. */
    private static String storedAccount(Context context, String targetPackage) {
        String token = loadToken(context, targetPackage);
        JSONObject claims = token == null ? null : claims(token);
        String account = claims == null ? "" : claims.optString("sub");
        return account.isEmpty() ? null : account;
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
        JSONObject claims = claims(token);
        return claims == null ? -1 : claims.optLong("exp", 0) - System.currentTimeMillis() / 1000;
    }

    private static JSONObject claims(String token) {
        try {
            String[] parts = token.split("\\.");
            if (parts.length != 3) {
                return null;
            }
            byte[] json = Base64.decode(parts[1], Base64.URL_SAFE | Base64.NO_PADDING | Base64.NO_WRAP);
            JSONObject claims = new JSONObject(new String(json, StandardCharsets.UTF_8));
            String iss = claims.optString("iss");
            if (!"accounts.google.com".equals(iss) && !"https://accounts.google.com".equals(iss)) {
                return null;
            }
            return CLIENT_ID.equals(claims.optString("aud")) ? claims : null;
        } catch (Exception e) {
            return null;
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
            if (canReturnByItself(context)) {
                Os.setenv(AUTO_ENV, "1", true);
            } else {
                Os.unsetenv(AUTO_ENV);
            }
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
     * Runs in the process that hosts the game.
     */
    public static void watchRequests(Context context, String targetPackage, Class<? extends Activity> startActivity) {
        File dir = encryptedFile(context, targetPackage).getParentFile();
        Context app = context.getApplicationContext();
        GameSignals.watch(dir, REQUEST_FILE_NAME, () -> {
            File request = new File(dir, REQUEST_FILE_NAME);
            boolean quiet;
            try {
                quiet = REQUEST_QUIET.equals(new String(Files.readAllBytes(request.toPath()), StandardCharsets.UTF_8).trim());
            } catch (IOException e) {
                return; // our own delete below
            }
            if (!request.delete()) {
                return;
            }
            Log.i(TAG, "The game asked for a fresh Google sign-in" + (quiet ? " (by itself)" : ""));
            Intent intent = new Intent(app, startActivity);
            intent.putExtra(EXTRA_QUIET, quiet);
            intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            try {
                app.startActivity(intent);
            } catch (Exception e) {
                Log.e(TAG, "Could not open the sign-in page for the game", e);
            }
        });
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
