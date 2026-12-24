package dev.allofus.fusioncore.tools;

import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;

import java.io.IOException;
import java.security.KeyStore;
import java.util.Arrays;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/**
 * AES-GCM with a key that lives in the Android Keystore, for sign-in tokens kept on disk.
 * Format: one version byte, the 12-byte GCM nonce, then the ciphertext.
 */
final class TokenCipher {
    /** The name predates this class; changing it would make tokens stored by earlier builds unreadable. */
    private static final String KEY_ALIAS = "morerolesplus.itch.token";
    private static final String KEYSTORE = "AndroidKeyStore";
    private static final String CIPHER = "AES/GCM/NoPadding";
    private static final byte FORMAT_VERSION = 1;
    private static final int NONCE_BYTES = 12;
    private static final int TAG_BITS = 128;

    private TokenCipher() {
    }

    private static SecretKey key() throws Exception {
        KeyStore keyStore = KeyStore.getInstance(KEYSTORE);
        keyStore.load(null);
        KeyStore.Entry entry = keyStore.getEntry(KEY_ALIAS, null);
        if (entry instanceof KeyStore.SecretKeyEntry) {
            return ((KeyStore.SecretKeyEntry) entry).getSecretKey();
        }
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE);
        generator.init(new KeyGenParameterSpec.Builder(KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build());
        return generator.generateKey();
    }

    static byte[] encrypt(byte[] plain) throws Exception {
        Cipher cipher = Cipher.getInstance(CIPHER);
        // The Keystore insists on choosing the nonce itself; it is read back after init.
        cipher.init(Cipher.ENCRYPT_MODE, key());
        byte[] nonce = cipher.getIV();
        if (nonce == null || nonce.length != NONCE_BYTES) {
            throw new IllegalStateException("unexpected nonce length");
        }
        byte[] body = cipher.doFinal(plain);
        byte[] out = new byte[1 + NONCE_BYTES + body.length];
        out[0] = FORMAT_VERSION;
        System.arraycopy(nonce, 0, out, 1, NONCE_BYTES);
        System.arraycopy(body, 0, out, 1 + NONCE_BYTES, body.length);
        return out;
    }

    static byte[] decrypt(byte[] payload) throws Exception {
        if (payload.length < 1 + NONCE_BYTES + TAG_BITS / 8 || payload[0] != FORMAT_VERSION) {
            throw new IOException("unrecognised token file");
        }
        byte[] nonce = Arrays.copyOfRange(payload, 1, 1 + NONCE_BYTES);
        byte[] body = Arrays.copyOfRange(payload, 1 + NONCE_BYTES, payload.length);
        Cipher cipher = Cipher.getInstance(CIPHER);
        cipher.init(Cipher.DECRYPT_MODE, key(), new GCMParameterSpec(TAG_BITS, nonce));
        return cipher.doFinal(body);
    }
}
