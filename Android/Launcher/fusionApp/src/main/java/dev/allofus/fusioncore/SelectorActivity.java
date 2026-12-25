package dev.allofus.fusioncore;

import android.animation.ValueAnimator;
import android.app.ActivityManager;
import android.content.Intent;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;
import android.graphics.drawable.Drawable;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.util.Log;
import android.view.View;
import android.view.animation.LinearInterpolator;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.TextView;

import androidx.activity.result.ActivityResultLauncher;
import androidx.activity.result.contract.ActivityResultContracts;
import androidx.annotation.NonNull;
import androidx.appcompat.app.AppCompatActivity;
import androidx.core.content.ContextCompat;

import java.io.File;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.zip.ZipFile;

import dev.allofus.fusioncore.tools.CrashDetector;
import dev.allofus.fusioncore.tools.GoogleAuth;
import dev.allofus.fusioncore.tools.LogBundle;
import dev.allofus.fusioncore.tools.RetiredItchToken;
import dev.allofus.fusioncore.mods.ModCatalog;
import dev.allofus.fusioncore.mods.ModDownloader;
import dev.allofus.fusioncore.mods.ModStore;
import dev.allofus.fusioncore.tools.Utilities;
import dev.allofus.fusioncore.ui.FuseView;
import dev.allofus.fusioncore.ui.Motion;

/** Home screen: the mod list, one launch card for the chosen mod, status rows, and the secondary actions. */
public class SelectorActivity extends AppCompatActivity {
    private static final String TAG = "FusionCore";
    private static final String[] UNITY_ABIS = {"arm64-v8a", "armeabi-v7a", "x86_64", "x86"};
    public static final String TARGET_PACKAGE = "com.innersloth.spacemafia";
    /** The web role maker; a role made there is pasted into the game with /role import. */
    /** Set on the intent that brings the player back after the sign-in page. */
    static final String EXTRA_AFTER_SIGN_IN = "after_sign_in";
    /** Set when the process restarted to switch mods: launch the chosen mod straight away. */
    static final String EXTRA_LAUNCH_NOW = "launch_now";
    /** Set by a room link: the room belongs to the mod that reads the link, which starts as before. */
    static final String EXTRA_JOIN_ROOM = "join_room";
    private boolean joinPending;
    private static final int AUTO_LAUNCH_SECONDS = 3;

    private String pendingLaunchPackage;
    private boolean targetInstalled;
    private Handler handler;
    private int countdownLeft;
    private final Runnable countdownTick = this::onCountdownTick;

    private View launchCard;
    private TextView launchHint;
    private FuseView launchProgress;
    private ValueAnimator burnAnimator;

    private File modsRoot;
    private ModCatalog catalog;
    private android.widget.LinearLayout modList;
    private final Map<String, View> modRows = new java.util.HashMap<>();
    /** The mod being downloaded (one at a time) and the flag that cancels it. */
    private String downloadingId;
    private AtomicBoolean downloadCancel;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        if (savedInstanceState == null && openedFromIcon(getIntent()) && BootstrapActivity.isGameActivityStarted() && moveGameTaskToFront()) {
            // The game lives in its own task, so the app icon opens this screen instead of the
            // running match. Go straight back to it; the "choose a mod" shortcut still opens this screen.
            // Not finishAndRemoveTask(): Android may end the whole process with the task, and the game with it.
            finish();
            return;
        }
        setContentView(R.layout.activity_selector);
        Utilities.initStorage(this);

        View root = findViewById(R.id.selector_root);
        int basePadding = Math.round(getResources().getDisplayMetrics().density * 16f);
        Utilities.applyWindowInsets(root, basePadding);

        launchCard = findViewById(R.id.home_launch_card);
        launchHint = findViewById(R.id.home_launch_hint);
        launchProgress = findViewById(R.id.home_launch_progress);
        modList = findViewById(R.id.home_mod_list);
        modsRoot = ModStore.modsRoot(TARGET_PACKAGE);
        takeJoin(getIntent());

        handler = new Handler(getMainLooper());
        findViewById(R.id.selector_google_button).setOnClickListener(v -> {
            stopCountdown();
            if (GoogleAuth.isFresh(this, TARGET_PACKAGE)) {
                GoogleAuth.signOut(this, TARGET_PACKAGE);
                refreshSignInStatus();
            } else {
                signInOrOfferAutomatic();
            }
        });
        launchCard.setOnClickListener(v -> {
            if (canLaunch()) {
                maybeLaunchBootstrap(TARGET_PACKAGE);
            }
        });
        findViewById(R.id.selector_action_settings).setOnClickListener(v -> {
            stopCountdown();
            Intent intent = new Intent(this, GameSettingsActivity.class);
            intent.putExtra(GameSettingsActivity.EXTRA_PACKAGE_NAME, TARGET_PACKAGE);
            startActivity(intent);
        });
        findViewById(R.id.home_share_logs).setOnClickListener(v -> {
            stopCountdown();
            LogBundle.shareAsync(this, TARGET_PACKAGE);
        });
        handler.postDelayed(() -> {
            if (isFinishing() || isDestroyed()) {
                return;
            }
            // Reading the stored files stays off the main thread.
            new Thread(() -> {
                RetiredItchToken.delete(this, TARGET_PACKAGE);
                ModCatalog loaded = ModCatalog.load(this, modsRoot);
                runOnUiThread(() -> {
                    if (isFinishing() || isDestroyed()) {
                        return;
                    }
                    catalog = loaded;
                    targetInstalled = populateHome();
                    fetchCatalogAsync();
                    if (getIntent().getBooleanExtra(EXTRA_LAUNCH_NOW, false)) {
                        getIntent().removeExtra(EXTRA_LAUNCH_NOW);
                        if (canLaunch()) {
                            maybeLaunchBootstrap(TARGET_PACKAGE);
                            return;
                        }
                    }
                    boolean signedIn = refreshSignInStatus();
                    CrashDetector.init(this);
                    // A download cut off last time, or one the catalog already offered before, starts
                    // again from the cached catalog: the fetch below reports only a changed catalog.
                    autoUpdate();
                    // Launch by itself only once an account is attached; otherwise wait for
                    // the player to sign in or to tap the card.
                    // The voice chat needs the microphone; ask once, before the game takes the screen.
                    // The countdown starts after the answer (the dialog pauses this activity).
                    if (askMicrophoneOnce()) {
                        return;
                    }
                    launchOrRenew(signedIn);
                });
            }, "home-load").start();
        }, 100);
    }

    /** Starts the countdown when signed in; renews an expired sign-in first when that needs no tap. */
    private void launchOrRenew(boolean signedIn) {
        if (signedIn) {
            if (canAutoLaunch()) {
                startCountdown();
            }
            return;
        }
        // Once a minute at most: a refusal comes back to this screen.
        long now = android.os.SystemClock.elapsedRealtime();
        if (!targetInstalled || (lastRenewal != 0 && now - lastRenewal < 60000L)) {
            return;
        }
        lastRenewal = now;
        startSignIn(GoogleAuth.Mode.QUIET);
    }

    private static long lastRenewal;

    private boolean startSignIn(GoogleAuth.Mode mode) {
        return GoogleAuth.startSignIn(this, TARGET_PACKAGE, mode, GoogleAuthReturnActivity.class, getString(R.string.google_return_button), R.drawable.ic_back);
    }

    /**
     * Signs in; while Google's answer cannot come back by itself, first offers the system setting
     * that allows it (Android 12+; older versions ask which app opens the link on their own).
     */
    private void signInOrOfferAutomatic() {
        if (GoogleAuth.canReturnByItself(this)) {
            startSignIn(GoogleAuth.Mode.ASK);
            return;
        }
        if (android.os.Build.VERSION.SDK_INT < android.os.Build.VERSION_CODES.S) {
            signInWithButton();
            return;
        }
        new androidx.appcompat.app.AlertDialog.Builder(this)
                .setTitle(R.string.google_auto_title)
                .setMessage(R.string.google_auto_message)
                .setPositiveButton(R.string.google_auto_open_settings, (d, w) -> {
                    try {
                        startActivity(new Intent(android.provider.Settings.ACTION_APP_OPEN_BY_DEFAULT_SETTINGS,
                                android.net.Uri.parse("package:" + getPackageName())));
                    } catch (Exception e) {
                        Log.w(TAG, "The link settings are not available", e);
                        signInWithButton();
                    }
                })
                .setNegativeButton(R.string.google_auto_skip, (d, w) -> signInWithButton())
                .show();
    }

    private void signInWithButton() {
        android.widget.Toast.makeText(this, R.string.google_sign_in_hint, android.widget.Toast.LENGTH_LONG).show();
        startSignIn(GoogleAuth.Mode.ASK);
    }

    private static final int REQUEST_MICROPHONE = 7;
    private static final String PREFS = "mrp_launcher";
    private static final String PREF_MIC_ASKED = "mic_asked";

    /** Requests RECORD_AUDIO the first time only; true while the system dialog is up. */
    private boolean askMicrophoneOnce() {
        if (checkSelfPermission(android.Manifest.permission.RECORD_AUDIO) == android.content.pm.PackageManager.PERMISSION_GRANTED) {
            return false;
        }
        android.content.SharedPreferences prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
        if (prefs.getBoolean(PREF_MIC_ASKED, false)) {
            return false;
        }
        prefs.edit().putBoolean(PREF_MIC_ASKED, true).apply();
        requestPermissions(new String[]{android.Manifest.permission.RECORD_AUDIO}, REQUEST_MICROPHONE);
        return true;
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != REQUEST_MICROPHONE || isFinishing() || isDestroyed()) {
            return;
        }
        launchOrRenew(refreshSignInStatus());
    }

    /**
     * Updates the Google row and the launch hint; returns whether an account the
     * game can sign in with is stored (a Google sign-in with time left).
     */
    private boolean refreshSignInStatus() {
        long googleLeft = GoogleAuth.storedSecondsLeft(this, TARGET_PACKAGE);
        boolean googleFresh = googleLeft >= GoogleAuth.MIN_SECONDS_LEFT;
        TextView googleStatus = findViewById(R.id.selector_google_status);
        Button googleButton = findViewById(R.id.selector_google_button);
        if (googleFresh) {
            googleStatus.setText(getString(R.string.selector_google_expires, (int) (googleLeft / 60)));
        } else {
            googleStatus.setText(googleLeft == GoogleAuth.NONE ? R.string.selector_account_not_signed_in : R.string.selector_google_expired);
        }
        googleButton.setText(googleFresh ? R.string.selector_account_sign_out : R.string.selector_account_sign_in);
        if (!targetInstalled) {
            launchHint.setText(R.string.selector_target_not_installed);
        } else if (!selectedAvailable()) {
            launchHint.setText(R.string.home_launch_need_mod);
        } else if (!googleFresh) {
            launchHint.setText(R.string.home_launch_sign_in_google);
        } else if (countdownLeft <= 0) {
            launchHint.setText(R.string.home_launch_tap);
        }
        return googleFresh;
    }

    private void startCountdown() {
        stopCountdown();
        countdownLeft = AUTO_LAUNCH_SECONDS;
        launchProgress.setBurn(0f);
        launchProgress.setLit(true);
        if (Motion.enabled(this)) {
            burnAnimator = ValueAnimator.ofFloat(0f, 1f);
            burnAnimator.setDuration(AUTO_LAUNCH_SECONDS * 1000L);
            burnAnimator.setInterpolator(new LinearInterpolator());
            burnAnimator.addUpdateListener(a -> launchProgress.setBurn((float) a.getAnimatedValue()));
            burnAnimator.start();
        }
        onCountdownTick();
    }

    private void onCountdownTick() {
        if (countdownLeft <= 0) {
            cancelBurn();
            launchProgress.setLit(false);
            if (canLaunch()) {
                maybeLaunchBootstrap(TARGET_PACKAGE);
            }
            return;
        }
        if (burnAnimator == null) {
            // Animation is off in system settings: step the ember once per second instead.
            launchProgress.setBurn(1f - countdownLeft / (float) AUTO_LAUNCH_SECONDS);
        }
        launchHint.setText(getString(R.string.home_launch_countdown, countdownLeft));
        countdownLeft--;
        handler.postDelayed(countdownTick, 1000L);
    }

    /** Opens a web page in a custom tab, falling back to the default browser. */
    private void openWebPage(String url) {
        android.net.Uri uri = android.net.Uri.parse(url);
        try {
            new androidx.browser.customtabs.CustomTabsIntent.Builder().build().launchUrl(this, uri);
        } catch (Exception e) {
            try {
                startActivity(new Intent(Intent.ACTION_VIEW, uri));
            } catch (Exception inner) {
                Log.e(TAG, "No browser available", inner);
            }
        }
    }

    private void stopCountdown() {
        if (handler != null) {
            handler.removeCallbacks(countdownTick);
        }
        cancelBurn();
        if (countdownLeft > 0) {
            countdownLeft = 0;
            launchProgress.setLit(false);
            if (canLaunch()) {
                launchHint.setText(R.string.home_launch_tap);
            }
        }
    }

    private void cancelBurn() {
        if (burnAnimator != null) {
            burnAnimator.cancel();
            burnAnimator = null;
        }
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        if (takeJoin(intent) && catalog != null) {
            stopCountdown();
            renderMods();
            if (refreshSignInStatus() && canAutoLaunch()) {
                startCountdown();
            }
            return;
        }
        if (!intent.getBooleanExtra(EXTRA_AFTER_SIGN_IN, false)) {
            return;
        }
        // Coming back from the sign-in page: the activity already exists, so refresh the row and
        // start the game the same way a fresh launch would once an account is attached.
        boolean signedIn = refreshSignInStatus();
        if (signedIn && canAutoLaunch()) {
            startCountdown();
        }
    }

    @Override
    protected void onPause() {
        super.onPause();
        stopCountdown();
    }

    @Override
    protected void onDestroy() {
        if (downloadCancel != null) {
            downloadCancel.set(true);
        }
        if (handler != null) {
            handler.removeCallbacksAndMessages(null);
        }
        cancelBurn();
        super.onDestroy();
    }

    /** Fills the launch card and the status rows; returns whether the game is installed. */
    private boolean populateHome() {
        List<AppEntry> installedTargets = resolveInstalledTargets();
        AppEntry game = installedTargets.isEmpty() ? null : installedTargets.get(0);

        ImageView icon = findViewById(R.id.home_launch_icon);
        TextView gameVersion = findViewById(R.id.home_game_version);
        TextView modVersion = findViewById(R.id.home_mod_version);
        TextView missing = findViewById(R.id.selector_empty);

        if (game != null) {
            icon.setImageDrawable(game.icon != null ? game.icon : getPackageManager().getDefaultActivityIcon());
            gameVersion.setText(Utilities.formatVersionText(game.versionName, game.versionCode));
            missing.setVisibility(View.GONE);
            launchCard.setEnabled(true);
            launchCard.setAlpha(1f);
        } else {
            icon.setImageDrawable(getPackageManager().getDefaultActivityIcon());
            gameVersion.setText(R.string.home_row_game_none);
            missing.setVisibility(View.VISIBLE);
            launchCard.setEnabled(false);
            launchCard.setAlpha(0.6f);
        }

        targetInstalled = game != null;
        renderMods();
        return targetInstalled;
    }

    private ModCatalog.Entry selectedEntry() {
        if (catalog == null) {
            return null;
        }
        ModCatalog.Entry entry = catalog.find(ModStore.selected(this));
        if (entry == null || !selectable(entry)) {
            // The remembered mod is gone from the list or no longer offered: fall back to one
            // the player can start, so the launch card never points at nothing.
            ModCatalog.Entry fallback = null;
            for (ModCatalog.Entry e : catalog.entries()) {
                if (ModStore.available(this, modsRoot, e)) {
                    fallback = e;
                    break;
                }
            }
            if (fallback != null) {
                entry = fallback;
                ModStore.select(this, entry.id);
            }
        }
        return entry;
    }

    /** A card can be chosen when the mod is here or can be downloaded by this launcher. */
    private boolean selectable(ModCatalog.Entry entry) {
        return ModStore.available(this, modsRoot, entry)
                || (entry.downloadable() && !entry.launcherTooOld())
                || entry.id.equals(downloadingId);
    }

    private boolean selectedAvailable() {
        ModCatalog.Entry entry = selectedEntry();
        return entry != null && !entry.id.equals(downloadingId) && ModStore.available(this, modsRoot, entry);
    }

    private boolean canLaunch() {
        return targetInstalled && selectedAvailable();
    }

    /**
     * The countdown starts the game by itself only while there is a single mod to play: with a
     * second one installed the player may have opened the launcher to switch, so it waits.
     */
    private boolean canAutoLaunch() {
        if (!canLaunch() || catalog == null) {
            return false;
        }
        if (joinPending) {
            return true;
        }
        int playable = 0;
        for (ModCatalog.Entry entry : catalog.entries()) {
            if (ModStore.available(this, modsRoot, entry)) {
                playable++;
            }
        }
        return playable <= 1;
    }

    /** A room link selects the mod that reads it (room links are that mod's own scheme). */
    private boolean takeJoin(Intent intent) {
        if (intent == null || !intent.getBooleanExtra(EXTRA_JOIN_ROOM, false)) {
            return false;
        }
        intent.removeExtra(EXTRA_JOIN_ROOM);
        joinPending = true;
        ModStore.select(this, ModStore.DEFAULT_MOD);
        return true;
    }

    /** Fetches the catalog in the background and redraws the list when it changed. */
    private void fetchCatalogAsync() {
        if (ModCatalog.catalogUrl(modsRoot) == null) {
            return;
        }
        new Thread(() -> {
            boolean changed = ModCatalog.fetch(modsRoot);
            ModCatalog loaded = changed ? ModCatalog.load(this, modsRoot) : null;
            runOnUiThread(() -> {
                if (isFinishing() || isDestroyed()) {
                    return;
                }
                if (loaded != null) {
                    catalog = loaded;
                    renderMods();
                    refreshSignInStatus();
                }
                autoUpdate();
            });
        }, "catalog-fetch").start();
    }

    /**
     * Fetches, one at a time, a newer build of every mod already on this device (bundled or
     * downloaded before) and the chosen mod when it is not here yet. Not while the game runs in
     * this process: its DLL is in use.
     */
    private void autoUpdate() {
        if (downloadingId != null || isFinishing() || isDestroyed()
                || BootstrapActivity.isGameLoaded() || BootstrapActivity.isGameActivityStarted()) {
            return;
        }
        ModCatalog.Entry chosen = selectedEntry();
        for (ModCatalog.Entry entry : catalog.entries()) {
            if (!entry.downloadable() || entry.launcherTooOld()) {
                continue;
            }
            boolean update = ModStore.updateAvailable(this, modsRoot, entry);
            boolean missingChosen = chosen != null && chosen.id.equals(entry.id)
                    && !ModStore.available(this, modsRoot, entry);
            if (update || missingChosen) {
                Log.i(TAG, "Auto-download of " + entry.id + " " + entry.version);
                startDownload(entry);
                return;
            }
        }
    }

    /** Draws one card per mod and updates the launch card for the chosen one. */
    private void renderMods() {
        modList.removeAllViews();
        modRows.clear();
        ModCatalog.Entry chosen = selectedEntry();
        if (catalog != null) {
            android.view.LayoutInflater inflater = getLayoutInflater();
            java.util.Locale locale = getResources().getConfiguration().getLocales().get(0);
            for (ModCatalog.Entry entry : catalog.entries()) {
                View row = inflater.inflate(R.layout.item_mod, modList, false);
                ((TextView) row.findViewById(R.id.mod_name)).setText(entry.name != null ? entry.name : entry.id);
                TextView summary = row.findViewById(R.id.mod_summary);
                String text = entry.summaryFor(locale);
                summary.setText(text);
                summary.setVisibility(text.isEmpty() ? View.GONE : View.VISIBLE);
                boolean isChosen = entry == chosen;
                ((android.widget.RadioButton) row.findViewById(R.id.mod_selected)).setChecked(isChosen);
                ((com.google.android.material.card.MaterialCardView) row).setStrokeColor(
                        ContextCompat.getColor(this, isChosen ? R.color.lc_ember : R.color.lc_ash_line));
                boolean selectable = selectable(entry);
                row.setAlpha(selectable ? 1f : 0.6f);
                row.setOnClickListener(v -> {
                    if (!selectable || entry == selectedEntry()) {
                        return;
                    }
                    stopCountdown();
                    joinPending = false;
                    ModStore.select(this, entry.id);
                    renderMods();
                    refreshSignInStatus();
                });
                bindModState(row, entry);
                modRows.put(entry.id, row);
                modList.addView(row);
            }
        }

        TextView title = findViewById(R.id.home_launch_title);
        TextView modVersion = findViewById(R.id.home_mod_version);
        if (chosen != null) {
            title.setText(getString(R.string.home_launch_title_mod, chosen.name != null ? chosen.name : chosen.id));
            modVersion.setText(statusText(chosen));
        } else {
            title.setText(R.string.home_launch_title);
            modVersion.setText(R.string.home_row_mod_none);
        }
        boolean enabled = canLaunch();
        launchCard.setEnabled(enabled);
        launchCard.setAlpha(enabled ? 1f : 0.6f);
    }

    private String statusText(ModCatalog.Entry entry) {
        ModStore.Installed have = ModStore.installed(modsRoot, entry);
        String haveVersion = have != null ? have.version : ModStore.bundledVersion(this, entry);
        if (haveVersion != null) {
            if (ModStore.updateAvailable(this, modsRoot, entry)) {
                return getString(R.string.mod_status_update, haveVersion, entry.version);
            }
            return have != null && !"bundled".equals(have.source)
                    ? getString(R.string.mod_status_installed, haveVersion)
                    : getString(R.string.mod_status_bundled, haveVersion);
        }
        if (entry.launcherTooOld()) {
            return getString(R.string.mod_status_launcher_too_old);
        }
        if (entry.downloadable()) {
            return getString(R.string.mod_status_not_downloaded,
                    entry.size > 0 ? android.text.format.Formatter.formatShortFileSize(this, entry.size) : "?");
        }
        return getString(R.string.mod_status_unavailable);
    }

    private void bindModState(View row, ModCatalog.Entry entry) {
        TextView status = row.findViewById(R.id.mod_status);
        Button action = row.findViewById(R.id.mod_action);
        android.widget.ProgressBar bar = row.findViewById(R.id.mod_progress);
        if (entry.id.equals(downloadingId)) {
            status.setText(getString(R.string.mod_status_downloading, 0));
            bar.setVisibility(View.VISIBLE);
            bar.setIndeterminate(true);
            action.setVisibility(View.VISIBLE);
            action.setText(R.string.mod_action_cancel);
            action.setEnabled(true);
            action.setOnClickListener(v -> {
                if (downloadCancel != null) {
                    downloadCancel.set(true);
                }
            });
            return;
        }
        status.setText(statusText(entry));
        bar.setVisibility(View.GONE);
        boolean canDownload = entry.downloadable() && !entry.launcherTooOld();
        boolean have = ModStore.available(this, modsRoot, entry);
        if (canDownload && (!have || ModStore.updateAvailable(this, modsRoot, entry))) {
            action.setVisibility(View.VISIBLE);
            action.setText(have ? R.string.mod_action_update : R.string.mod_action_download);
            action.setEnabled(downloadingId == null);
            action.setOnClickListener(v -> startDownload(entry));
        } else {
            action.setVisibility(View.GONE);
        }
    }

    private void startDownload(ModCatalog.Entry entry) {
        if (downloadingId != null) {
            return;
        }
        stopCountdown();
        downloadingId = entry.id;
        AtomicBoolean cancel = new AtomicBoolean(false);
        downloadCancel = cancel;
        renderMods();
        refreshSignInStatus();
        new Thread(() -> {
            ModDownloader.Failure failure = null;
            try {
                ModDownloader.download(modsRoot, entry, (done, total) -> runOnUiThread(() -> showProgress(entry.id, done, total)), cancel);
            } catch (ModDownloader.Failure f) {
                Log.w(TAG, "Download of " + entry.id + " failed: " + f.getMessage());
                failure = f;
            }
            ModDownloader.Failure result = failure;
            runOnUiThread(() -> {
                if (downloadCancel == cancel) {
                    downloadingId = null;
                    downloadCancel = null;
                }
                if (isFinishing() || isDestroyed()) {
                    return;
                }
                if (result != null && result.reason != ModDownloader.Reason.CANCELLED) {
                    int message = switch (result.reason) {
                        case CHECK -> R.string.mod_download_failed_check;
                        case SPACE -> R.string.mod_download_failed_space;
                        default -> R.string.mod_download_failed_network;
                    };
                    android.widget.Toast.makeText(this, message, android.widget.Toast.LENGTH_LONG).show();
                }
                renderMods();
                refreshSignInStatus();
                if (result == null) {
                    autoUpdate();
                }
            });
        }, "mod-download").start();
    }

    private void showProgress(String id, long done, long total) {
        View row = modRows.get(id);
        if (row == null || !id.equals(downloadingId)) {
            return;
        }
        android.widget.ProgressBar bar = row.findViewById(R.id.mod_progress);
        TextView status = row.findViewById(R.id.mod_status);
        if (total > 0) {
            int permille = (int) Math.min(1000, done * 1000 / total);
            bar.setIndeterminate(false);
            bar.setProgress(permille);
            status.setText(getString(R.string.mod_status_downloading, permille / 10));
        }
    }

    /**
     * The game of another mod already runs in this process and cannot be unloaded: end the
     * game task and the process, and come back with the chosen mod launching right away.
     */
    private void restartForSwitch() {
        ModCatalog.Entry entry = selectedEntry();
        String name = entry != null && entry.name != null ? entry.name : "";
        android.widget.Toast.makeText(this, getString(R.string.mod_switch_restart, name), android.widget.Toast.LENGTH_SHORT).show();
        ActivityManager am = (ActivityManager) getSystemService(ACTIVITY_SERVICE);
        if (am != null) {
            String stub = StubActivity.class.getName();
            for (ActivityManager.AppTask task : am.getAppTasks()) {
                ActivityManager.RecentTaskInfo info = task.getTaskInfo();
                if (info != null && info.baseActivity != null && stub.equals(info.baseActivity.getClassName())) {
                    task.finishAndRemoveTask();
                }
            }
        }
        Intent intent = new Intent(this, SelectorActivity.class);
        intent.putExtra(EXTRA_LAUNCH_NOW, true);
        intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TASK);
        startActivity(intent);
        handler.postDelayed(() -> {
            Log.i(TAG, "Ending the process to switch mods");
            android.os.Process.killProcess(android.os.Process.myPid());
        }, 400);
    }


    private List<AppEntry> resolveInstalledTargets() {
        PackageManager pm = getPackageManager();
        List<AppEntry> result = new ArrayList<>();
        Set<String> seenPackages = new HashSet<>();

        Intent launchIntent = new Intent(Intent.ACTION_MAIN);
        launchIntent.addCategory(Intent.CATEGORY_LAUNCHER);
        List<ResolveInfo> activities = pm.queryIntentActivities(launchIntent, PackageManager.MATCH_ALL);

        for (ResolveInfo resolveInfo : activities) {
            String packageName = resolveInfo.activityInfo.packageName;
            if (packageName == null || !seenPackages.add(packageName)) {
                continue;
            }
            if (packageName.equals(getPackageName())) {
                continue;
            }
            if (!TARGET_PACKAGE.equals(packageName)) {
                continue;
            }

            ApplicationInfo info;
            try {
                info = pm.getApplicationInfo(packageName, 0);
            }
            catch (PackageManager.NameNotFoundException e) {
                continue;
            }

            if ((info.flags & ApplicationInfo.FLAG_SYSTEM) != 0) {
                continue;
            }

            if (!hasIl2Cpp(info)) {
                continue;
            }

            String label = packageName;
            Drawable icon = pm.getDefaultActivityIcon();
            String versionName = "Unknown";
            long versionCode = 0L;
            try {
                label = pm.getApplicationLabel(info).toString();
                icon = pm.getApplicationIcon(info);

                PackageInfo packageInfo;
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    packageInfo = pm.getPackageInfo(packageName, PackageManager.PackageInfoFlags.of(0));
                } else {
                    packageInfo = pm.getPackageInfo(packageName, 0);
                }
                if (packageInfo.versionName != null && !packageInfo.versionName.isEmpty()) {
                    versionName = packageInfo.versionName;
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                    versionCode = packageInfo.getLongVersionCode();
                } else {
                    //noinspection deprecation
                    versionCode = packageInfo.versionCode;
                }
            } catch (Exception e) {
                Log.w(TAG, "Failed to resolve metadata for package: " + packageName, e);
            }

            Log.i(TAG, "Found installed target: " + packageName + " (" + label + ")");
            result.add(new AppEntry(packageName, label, icon, versionName, versionCode));
        }

        return result;
    }

    private static boolean hasIl2Cpp(ApplicationInfo info) {
        List<String> apkPaths = new ArrayList<>();
        if (info.sourceDir != null) {
            apkPaths.add(info.sourceDir);
        }
        if (info.splitSourceDirs != null) {
            Collections.addAll(apkPaths, info.splitSourceDirs);
        }
        for (String apk : apkPaths) {
            if (apkContainsIl2Cpp(apk)) {
                return true;
            }
        }

        String nativeDir = info.nativeLibraryDir;
        if (nativeDir != null && !nativeDir.isEmpty()) {
            File dir = new File(nativeDir);
            if (new File(dir, "libil2cpp.so").exists()) {
                return true;
            }
            File[] abiDirs = dir.listFiles();
            if (abiDirs != null) {
                for (File abiDir : abiDirs) {
                    if (abiDir.isDirectory() && new File(abiDir, "libil2cpp.so").exists()) {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static boolean apkContainsIl2Cpp(String apkPath) {
        try {
            try (ZipFile zip = new ZipFile(apkPath)) {
                for (String abi : UNITY_ABIS) {
                    if (zip.getEntry("lib/" + abi + "/libil2cpp.so") != null) {
                        return true;
                    }
                }
            }
        } catch (Exception e) {
            // Unreadable APK; fall through to the nativeLibraryDir check.
        }
        return false;
    }

    private void launchBootstrap(String packageName) {
        dev.allofus.fusioncore.tools.BootTimeline.reset();
        dev.allofus.fusioncore.tools.BootTimeline.mark("selector");
        Intent intent = new Intent(this, BootstrapActivity.class);
        intent.putExtra(BootstrapActivity.EXTRA_TARGET_PACKAGE, packageName);
        intent.addFlags(Intent.FLAG_ACTIVITY_NO_ANIMATION | Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP);
        startActivity(intent);
        //noinspection deprecation
        overridePendingTransition(0, 0);
        finish();
        //noinspection deprecation
        overridePendingTransition(0, 0);
    }

    private final ActivityResultLauncher<String[]> requestPermissionsLauncher =
            registerForActivityResult(new ActivityResultContracts.RequestMultiplePermissions(), isGrantedMap -> {
                for (Map.Entry<String, Boolean> entry : isGrantedMap.entrySet()) {
                    String permission = entry.getKey();
                    boolean isGranted = entry.getValue();

                    if (isGranted) {
                        Log.i(TAG, "Got permission: " +permission);
                    } else {
                        Log.e(TAG, "Permission denied: " +permission);
                    }
                }

                String packageName = pendingLaunchPackage;
                pendingLaunchPackage = null;
                if (packageName != null) {
                    launchBootstrap(packageName);
                }
            });

    private static boolean openedFromIcon(Intent intent) {
        return intent != null && Intent.ACTION_MAIN.equals(intent.getAction()) && intent.hasCategory(Intent.CATEGORY_LAUNCHER);
    }

    private boolean moveGameTaskToFront() {
        ActivityManager am = (ActivityManager) getSystemService(ACTIVITY_SERVICE);
        if (am == null) return false;
        String stub = StubActivity.class.getName();
        for (ActivityManager.AppTask task : am.getAppTasks()) {
            ActivityManager.RecentTaskInfo info = task.getTaskInfo();
            if (info == null) continue;
            boolean isGameTask = (info.topActivity != null && stub.equals(info.topActivity.getClassName()))
                    || (info.baseActivity != null && stub.equals(info.baseActivity.getClassName()))
                    || (info.baseIntent != null && info.baseIntent.getComponent() != null
                        && stub.equals(info.baseIntent.getComponent().getClassName()));
            if (isGameTask) {
                Log.i(TAG, "Moving game task to front");
                task.moveToFront();
                return true;
            }
        }
        return false;
    }

    private void maybeLaunchBootstrap(String packageName) {
        stopCountdown();

        String active = ModStore.activeMod();
        if ((BootstrapActivity.isGameLoaded() || BootstrapActivity.isGameActivityStarted())
                && active != null && !active.equals(ModStore.selected(this))) {
            restartForSwitch();
            return;
        }

        if (BootstrapActivity.isGameActivityStarted()) {
            // The game already runs in this process. Bootstrapping it a second time would
            // create a second UnityPlayer, which Unity aborts on; bring the running game
            // back to the front instead.
            // Starting StubActivity here would create a plain stub (the game intent is only
            // swapped for the game activity in newActivity), so move the game task instead.
            Log.i(TAG, "Game already loaded in this process; returning to it");
            if (!moveGameTaskToFront()) {
                // The game task is gone but this process still holds the old UnityPlayer, so
                // it cannot bootstrap again; end the process so the next tap starts clean.
                Log.w(TAG, "Game task not found; ending the process so the next launch bootstraps again");
                finish();
                android.os.Process.killProcess(android.os.Process.myPid());
                return;
            }
            finish();
            return;
        }
        if (BootstrapActivity.isGameLoaded()) {
            // Bootstrap is still preparing the game in this process. Starting the stub now
            // would create a plain StubActivity that the later game intent could only reach
            // through onNewIntent, so the game would never start; leave the bootstrap alone.
            Log.i(TAG, "Bootstrap already in progress in this process; not starting again");
            finish();
            return;
        }

        try {
            var packageInfo = getPackageManager().getPackageInfo(packageName, PackageManager.GET_PERMISSIONS);
            var perms = packageInfo.requestedPermissions;
            if (perms != null) {
                // Only permissions this launcher declares itself can be granted; the game may
                // list more, and asking for those would just be refused every launch.
                var ownInfo = getPackageManager().getPackageInfo(getPackageName(), PackageManager.GET_PERMISSIONS);
                Set<String> declared = new HashSet<>();
                if (ownInfo.requestedPermissions != null) {
                    declared.addAll(Arrays.asList(ownInfo.requestedPermissions));
                }
                ArrayList<String> newPerms = new ArrayList<>();
                for (var p : perms) {
                    if (declared.contains(p) && ContextCompat.checkSelfPermission(this, p) != PackageManager.PERMISSION_GRANTED) {
                        newPerms.add(p);
                    }
                }

                if (!newPerms.isEmpty()) {
                    pendingLaunchPackage = packageName;
                    requestPermissionsLauncher.launch(newPerms.toArray(new String[0]));
                    return;
                }
            }
        } catch (Exception e) {
            Log.e(TAG, "Failure getting package info for " + packageName, e);
        }

        launchBootstrap(packageName);
    }

    private record AppEntry(String packageName, String label, Drawable icon, String versionName,
                            long versionCode) {

        @NonNull
        @Override
        public String toString() {
            if (label.equals(packageName)) {
                return packageName;
            }
            return label + " (" + packageName + ")";
        }
    }
}
