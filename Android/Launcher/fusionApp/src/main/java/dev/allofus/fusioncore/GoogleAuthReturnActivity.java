package dev.allofus.fusioncore;

import android.content.Intent;
import android.os.Bundle;
import android.widget.Toast;

import androidx.appcompat.app.AppCompatActivity;

import dev.allofus.fusioncore.tools.GoogleAuth;

/** Receives the page address from the Google sign-in tab's toolbar button. */
public class GoogleAuthReturnActivity extends AppCompatActivity {
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        boolean ok = GoogleAuth.handleReturn(this, SelectorActivity.TARGET_PACKAGE, getIntent().getData());
        Toast.makeText(this, ok ? R.string.google_sign_in_done : R.string.google_sign_in_failed, Toast.LENGTH_LONG).show();
        if (BootstrapActivity.isGameLoaded()) {
            // Signed in again during play: the game picks the token up from the live copy. Bring the
            // game back over the sign-in tab (the tab stays open after its button is used).
            Intent game = new Intent(this, StubActivity.class);
            game.addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
            try {
                startActivity(game);
            } catch (Exception ignored) {
            }
            finish();
            return;
        }
        Intent back = new Intent(this, SelectorActivity.class);
        back.putExtra(SelectorActivity.EXTRA_AFTER_SIGN_IN, ok);
        back.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        startActivity(back);
        finish();
    }
}
