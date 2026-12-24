package dev.allofus.fusioncore.tools;

import android.content.Context;
import android.util.Log;

import java.io.File;

/** Deletes the itch.io token earlier builds stored; the launcher no longer signs in with itch.io. */
public final class RetiredItchToken {
    private static final String NAME = "MoreRolesPlus.ItchApiKey";

    private RetiredItchToken() {
    }

    public static void delete(Context context, String targetPackage) {
        File dir = new File(context.getFilesDir(), targetPackage);
        File config = new File(new File(dir, "BepInEx"), "config");
        boolean had = false;
        for (String suffix : new String[]{".enc", ".enc.tmp", ".failed", ".txt", ".txt.failed"}) {
            had |= new File(dir, NAME + suffix).delete();
            had |= new File(config, NAME + suffix).delete();
        }
        if (had) {
            context.deleteSharedPreferences("itch_auth");
            Log.i("RetiredItchToken", "Removed the stored itch.io token");
        }
    }
}
