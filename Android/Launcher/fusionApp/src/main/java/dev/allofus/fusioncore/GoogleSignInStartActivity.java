package dev.allofus.fusioncore;

import android.app.Activity;
import android.os.Bundle;

import dev.allofus.fusioncore.tools.GoogleAuth;

/**
 * Opens the Google sign-in tab when the game asks for it ({@code morerolesplus://google-sign-in},
 * sent when the stored sign-in is about to expire during play). It only opens the sign-in page.
 */
public class GoogleSignInStartActivity extends Activity {
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        GoogleAuth.startSignIn(this, GoogleAuthReturnActivity.class, getString(R.string.google_return_button), R.drawable.ic_back);
        finish();
    }
}
