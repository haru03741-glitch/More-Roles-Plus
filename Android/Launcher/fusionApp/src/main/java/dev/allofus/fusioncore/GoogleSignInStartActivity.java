package dev.allofus.fusioncore;

import android.app.Activity;
import android.os.Bundle;

import dev.allofus.fusioncore.tools.GoogleAuth;

/**
 * Opens the Google sign-in tab when the game asks for it (the stored sign-in is about to expire
 * during play; see {@link GoogleAuth#watchRequests}).
 */
public class GoogleSignInStartActivity extends Activity {
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        GoogleAuth.Mode mode = getIntent().getBooleanExtra(GoogleAuth.EXTRA_QUIET, false) ? GoogleAuth.Mode.QUIET : GoogleAuth.Mode.QUIET_THEN_ASK;
        GoogleAuth.startSignIn(this, SelectorActivity.TARGET_PACKAGE, mode, GoogleAuthReturnActivity.class, getString(R.string.google_return_button), R.drawable.ic_back);
        finish();
    }
}
