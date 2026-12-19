package dev.allofus.fusioncore.mods;

/** Compares dotted version strings such as "0.1.5" and "0.1.5.0" (missing parts count as 0). */
final class Versions {
    private Versions() {
    }

    static int compare(String a, String b) {
        String[] x = a == null ? new String[0] : a.trim().split("[.\\-+]");
        String[] y = b == null ? new String[0] : b.trim().split("[.\\-+]");
        int n = Math.max(x.length, y.length);
        for (int i = 0; i < n; i++) {
            String p = i < x.length ? x[i] : "0";
            String q = i < y.length ? y[i] : "0";
            int c;
            if (isNumber(p) && isNumber(q)) {
                c = Long.compare(Long.parseLong(p), Long.parseLong(q));
            } else {
                c = p.compareTo(q);
            }
            if (c != 0) {
                return c;
            }
        }
        return 0;
    }

    private static boolean isNumber(String s) {
        if (s.isEmpty() || s.length() > 18) {
            return false;
        }
        for (int i = 0; i < s.length(); i++) {
            if (!Character.isDigit(s.charAt(i))) {
                return false;
            }
        }
        return true;
    }
}
