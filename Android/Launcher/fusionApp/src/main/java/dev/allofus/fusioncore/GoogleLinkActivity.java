package dev.allofus.fusioncore;

import android.app.Activity;
import android.net.Uri;
import android.os.Bundle;
import android.util.Log;
import android.widget.Toast;

import androidx.browser.customtabs.CustomTabsClient;
import androidx.browser.customtabs.CustomTabsIntent;

import dev.allofus.fusioncore.tools.GoogleAuth;

/**
 * Receives Google's answer on its way to the Among Us account site, when the player has let this
 * app open that site's links. An answer this app did not ask for goes on to the browser untouched.
 */
public class GoogleLinkActivity extends Activity {
    private static final String TAG = "GoogleAuth";

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        Uri answer = getIntent().getData();
        if (!GoogleAuth.isAnswer(answer)) {
            finish();
            return;
        }
        GoogleAuth.Request request = GoogleAuth.takeRequest(this, answer);
        if (request == null) {
            passToBrowser(answer);
            finish();
            return;
        }
        new Thread(() -> {
            boolean ok = GoogleAuth.redeem(getApplicationContext(), SelectorActivity.TARGET_PACKAGE, answer);
            runOnUiThread(() -> done(request, answer, ok));
        }, "google-redeem").start();
    }

    private void done(GoogleAuth.Request request, Uri answer, boolean ok) {
        String button = getString(R.string.google_return_button);
        if (!ok && GoogleAuth.retry(this, request, answer, GoogleAuthReturnActivity.class, button, R.drawable.ic_back)) {
            finish();
            return;
        }
        if (!ok && request.mode == GoogleAuth.Mode.QUIET_THEN_ASK
                && GoogleAuth.startSignIn(this, SelectorActivity.TARGET_PACKAGE, GoogleAuth.Mode.ASK, GoogleAuthReturnActivity.class,
                        button, R.drawable.ic_back)) {
            finish();
            return;
        }
        if (request.mode == GoogleAuth.Mode.ASK) {
            Toast.makeText(this, ok ? R.string.google_sign_in_done : R.string.google_sign_in_failed_retry, Toast.LENGTH_LONG).show();
        }
        GoogleAuthReturnActivity.goBack(this, ok);
    }

    /** Names the browser explicitly: without that the link would come straight back here. */
    private void passToBrowser(Uri uri) {
        String browser = CustomTabsClient.getPackageName(this, null);
        if (browser == null) {
            Log.w(TAG, "No browser to hand the account site's link to");
            return;
        }
        CustomTabsIntent tab = new CustomTabsIntent.Builder().build();
        tab.intent.setPackage(browser);
        try {
            tab.launchUrl(this, uri);
        } catch (Exception e) {
            Log.w(TAG, "The browser did not take the account site's link", e);
        }
    }
}
