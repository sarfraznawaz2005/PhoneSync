package com.phonesync.app;

import android.content.Context;
import android.content.SharedPreferences;

import org.json.JSONObject;

import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.Map;

/** Paired PCs and small settings. */
final class Store {
    private static SharedPreferences p(Context c) {
        return c.getSharedPreferences("phonesync", Context.MODE_PRIVATE);
    }

    static synchronized Map<String, String> paired(Context c) {
        Map<String, String> m = new LinkedHashMap<>();
        try {
            JSONObject o = new JSONObject(p(c).getString("paired", "{}"));
            Iterator<String> it = o.keys();
            while (it.hasNext()) {
                String k = it.next();
                m.put(k, o.getString(k));
            }
        } catch (Exception ignored) {
        }
        return m;
    }

    static boolean isPaired(Context c, byte[] id) {
        return paired(c).containsKey(Crypto.b64(id));
    }

    static synchronized void addPaired(Context c, byte[] id, String name) {
        Map<String, String> m = paired(c);
        m.put(Crypto.b64(id), name);
        save(c, m);
    }

    static synchronized void removePaired(Context c, String idB64) {
        Map<String, String> m = paired(c);
        m.remove(idB64);
        save(c, m);
    }

    private static void save(Context c, Map<String, String> m) {
        p(c).edit().putString("paired", new JSONObject(m).toString()).apply();
    }

    static boolean smsOtp(Context c) {
        return p(c).getBoolean("smsOtp", false);
    }

    static void setSmsOtp(Context c, boolean v) {
        p(c).edit().putBoolean("smsOtp", v).apply();
    }

    static boolean skipOngoing(Context c) {
        return p(c).getBoolean("skipOngoing", true);
    }

    static void setSkipOngoing(Context c, boolean v) {
        p(c).edit().putBoolean("skipOngoing", v).apply();
    }
}
