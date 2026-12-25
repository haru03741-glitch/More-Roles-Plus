package dev.allofus.fusioncore;

import android.app.Activity;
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
        goBack(this, ok);
    }

    /** Leaves the sign-in tab for the running game, or for the home screen when none runs. */
    static void goBack(Activity from, boolean ok) {
        if (BootstrapActivity.isGameLoaded()) {
            // Signed in again during play: the game picks the token up from the live copy. Bring the
            // game back over the sign-in tab (the tab stays open after its button is used).
            Intent game = new Intent(from, StubActivity.class);
            game.addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
            try {
                from.startActivity(game);
            } catch (Exception ignored) {
            }
            from.finish();
            return;
        }
        Intent back = new Intent(from, SelectorActivity.class);
        back.putExtra(SelectorActivity.EXTRA_AFTER_SIGN_IN, ok);
        back.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TOP | Intent.FLAG_ACTIVITY_SINGLE_TOP);
        from.startActivity(back);
        from.finish();
    }
}
