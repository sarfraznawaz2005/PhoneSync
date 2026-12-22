package com.phonesync.app;

import android.app.Notification;
import android.app.PendingIntent;
import android.app.Person;
import android.app.RemoteInput;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.app.NotificationManager;
import android.media.AudioManager;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.drawable.Drawable;
import android.os.BatteryManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.Parcelable;
import android.os.StatFs;
import android.service.notification.StatusBarNotification;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.CopyOnWriteArrayList;

/** Shared state between the listener, the sync service and the sessions. */
final class Hub {
    static volatile Context app;
    static volatile Listener listener;
    static final CopyOnWriteArrayList<Session> sessions = new CopyOnWriteArrayList<>();
    static volatile Session pendingPair;

    private static final Map<String, String> labels = new HashMap<>();
    private static final Map<String, String> icons = new HashMap<>();
    /** OTP SMS items received directly (only when the SMS option is on). Newest last. */
    private static final List<JSONObject> smsItems = new ArrayList<>();

    static String deviceName() {
        String m = Build.MODEL == null ? "Android" : Build.MODEL;
        String b = Build.MANUFACTURER == null ? "" : Build.MANUFACTURER;
        if (!b.isEmpty() && !m.toLowerCase().startsWith(b.toLowerCase()))
            m = Character.toUpperCase(b.charAt(0)) + b.substring(1) + " " + m;
        return m;
    }

    // ---------- sending ----------

    /** All network sends go through one background thread (Android forbids network on the main thread). */
    static final java.util.concurrent.ExecutorService io = java.util.concurrent.Executors.newSingleThreadExecutor();

    static void broadcast(JSONObject m) {
        io.execute(() -> {
            for (Session s : sessions) if (s.paired) s.sendQuiet(m);
        });
    }

    static JSONObject info() {
        JSONObject o = new JSONObject();
        try {
            o.put("t", "info").put("model", deviceName()).put("android", Build.VERSION.RELEASE)
                    .put("sdk", Build.VERSION.SDK_INT).put("listener", listener != null);
            // every local address of the phone (Wi-Fi, hotspot...), so the PC can try each one
            o.put("ips", new org.json.JSONArray(SyncService.localIps()));
            // features this phone app supports; the PC shows their buttons only when listed
            o.put("caps", new org.json.JSONArray().put("ring").put("clip").put("call").put("ringer").put("apk").put("file"));
            Context c = app;
            if (c != null) {
                String rm = ringerName(c);
                if (rm != null) o.put("ringer", rm);
                // for "Show phone screen" on the PC (scrcpy over adb). Own try: "adb_wifi_enabled" is a hidden
                // key that newer Android may refuse; that must not lose the battery and storage below.
                try {
                    android.content.ContentResolver cr = c.getContentResolver();
                    o.put("devOptions", android.provider.Settings.Global.getInt(cr, android.provider.Settings.Global.DEVELOPMENT_SETTINGS_ENABLED, 0) == 1);
                    o.put("usbDebug", android.provider.Settings.Global.getInt(cr, android.provider.Settings.Global.ADB_ENABLED, 0) == 1);
                    o.put("wifiDebug", android.provider.Settings.Global.getInt(cr, "adb_wifi_enabled", 0) == 1);
                } catch (Exception ignored) {
                }
                Intent b = c.registerReceiver(null, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
                if (b != null) {
                    int lvl = b.getIntExtra(BatteryManager.EXTRA_LEVEL, -1);
                    int scale = b.getIntExtra(BatteryManager.EXTRA_SCALE, 100);
                    int st = b.getIntExtra(BatteryManager.EXTRA_STATUS, -1);
                    int temp = b.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, -1);
                    o.put("battery", lvl < 0 ? -1 : Math.round(lvl * 100f / scale));
                    o.put("charging", st == BatteryManager.BATTERY_STATUS_CHARGING || st == BatteryManager.BATTERY_STATUS_FULL);
                    if (temp > 0) o.put("batteryTemp", temp / 10.0);
                }
            }
            StatFs fs = new StatFs(Environment.getDataDirectory().getPath());
            o.put("storageFree", fs.getAvailableBytes()).put("storageTotal", fs.getTotalBytes());
        } catch (Exception ignored) {
        }
        return o;
    }

    /** Current ringer mode as "normal", "vibrate" or "silent". Null when it cannot be read. */
    static String ringerName(Context c) {
        try {
            AudioManager am = c.getSystemService(AudioManager.class);
            if (am == null) return null;
            switch (am.getRingerMode()) {
                case AudioManager.RINGER_MODE_SILENT: return "silent";
                case AudioManager.RINGER_MODE_VIBRATE: return "vibrate";
                default: return "normal";
            }
        } catch (Exception e) {
            return null;
        }
    }

    /** Sets the ringer mode ("normal", "vibrate", "silent"). Returns null when done, else a message for the user.
     *  Going to or from Silent needs Do Not Disturb access (apps with notification access have it). */
    static String setRinger(Context c, String mode) {
        int want;
        if ("silent".equals(mode)) want = AudioManager.RINGER_MODE_SILENT;
        else if ("vibrate".equals(mode)) want = AudioManager.RINGER_MODE_VIBRATE;
        else if ("normal".equals(mode)) want = AudioManager.RINGER_MODE_NORMAL;
        else return "Unknown ringer mode.";
        final String noAccess = "Allow Do Not Disturb access for PhoneSync on the phone (Settings › Notifications › Do Not Disturb access).";
        try {
            AudioManager am = c.getSystemService(AudioManager.class);
            if (am == null) return "Cannot change the ringer on this phone.";
            boolean touchesSilent = want == AudioManager.RINGER_MODE_SILENT || am.getRingerMode() == AudioManager.RINGER_MODE_SILENT;
            NotificationManager nm = c.getSystemService(NotificationManager.class);
            if (touchesSilent && nm != null && !nm.isNotificationPolicyAccessGranted()) return noAccess;
            // Android quirk: Vibrate -> Silent asked by an app can turn on Do Not Disturb but keep the real ringer
            // on Vibrate (the phone still vibrates, yet reports "silent"). Ring -> Silent works, so go through Ring.
            if (want == AudioManager.RINGER_MODE_SILENT && am.getRingerMode() == AudioManager.RINGER_MODE_VIBRATE)
                am.setRingerMode(AudioManager.RINGER_MODE_NORMAL);
            am.setRingerMode(want);
            return null;
        } catch (SecurityException e) {
            return noAccess;
        } catch (Exception e) {
            return "Could not change the ringer: " + e.getMessage();
        }
    }

    static JSONObject fullList() {
        JSONObject o = new JSONObject();
        JSONArray a = new JSONArray();
        try {
            Listener l = listener;
            if (l != null) {
                StatusBarNotification[] all = l.getActiveNotifications();
                if (all != null) for (StatusBarNotification s : all) {
                    JSONObject j = toJson(s);
                    if (j != null) a.put(j);
                }
            }
            synchronized (smsItems) {
                long cutoff = System.currentTimeMillis() - 15 * 60 * 1000L;
                // shortcut: smsItems is in memory only, an app restart loses it; save it (encrypted) if that matters
                int shown = a.length();   // compare with notifications only, not the SMS added below
                for (JSONObject j : smsItems) if (j.optLong("when") > cutoff || hiddenOnPhone(a, shown, j.optLong("when"))) a.put(j);
            }
            o.put("t", "list").put("items", a).put("listener", listener != null);
        } catch (Exception ignored) {
        }
        return o;
    }

    /** True when a notification still on the phone has its text hidden by Android and came with this SMS. The PC was
     *  asleep or away: it needs the old SMS copy to show the text. Same time window and text check as SameSms on the PC. */
    private static boolean hiddenOnPhone(JSONArray a, int count, long when) {
        for (int i = 0; i < count; i++) {
            JSONObject n = a.optJSONObject(i);
            if (Math.abs(n.optLong("when") - when) <= 180_000L && n.optString("text").toLowerCase(java.util.Locale.ROOT).contains("sensitive notification content hidden")) return true;
        }
        return false;
    }

    static void onPosted(StatusBarNotification sbn) {
        JSONObject j = toJson(sbn);
        if (j == null) return;
        try {
            broadcast(new JSONObject().put("t", "posted").put("n", j));
        } catch (Exception ignored) {
        }
    }

    static void onRemoved(StatusBarNotification sbn) {
        Context c = app;
        if (c != null && sbn.getPackageName().equals(c.getPackageName())) return;
        try {
            broadcast(new JSONObject().put("t", "removed").put("key", sbn.getKey()));
        } catch (Exception ignored) {
        }
    }

    static void onSms(String from, String body, long when) {
        try {
            JSONObject j = new JSONObject();
            j.put("key", "sms:" + when + ":" + from.hashCode()).put("pkg", "sms").put("app", "SMS")
                    .put("title", from).put("text", body).put("when", when).put("src", "sms")
                    .put("actions", new JSONArray());
            synchronized (smsItems) {
                smsItems.add(j);
                while (smsItems.size() > 20) smsItems.remove(0);
            }
            broadcast(new JSONObject().put("t", "posted").put("n", j));
        } catch (Exception ignored) {
        }
    }

    // ---------- notification -> json ----------

    private static String cs(CharSequence c) {
        return c == null ? "" : c.toString().trim();
    }

    static JSONObject toJson(StatusBarNotification sbn) {
        try {
            Context c = app;
            if (c == null || sbn.getPackageName().equals(c.getPackageName())) return null;
            Notification n = sbn.getNotification();
            if ((n.flags & Notification.FLAG_GROUP_SUMMARY) != 0) return null;
            // calls are ongoing foreground notifications: check them before the filters below
            String call = null;
            if (Notification.CATEGORY_CALL.equals(n.category)) {
                int type = n.extras.getInt("android.callType", 0);   // CallStyle: 1 incoming, 2 ongoing, 3 screening
                boolean incoming = type == 1 || type == 3 || (type == 0 && n.fullScreenIntent != null);
                boolean live = (n.flags & (Notification.FLAG_ONGOING_EVENT | Notification.FLAG_FOREGROUND_SERVICE)) != 0;
                // a call in progress is "ongoing"; other call notifications (e.g. missed calls) stay normal
                call = incoming ? "incoming" : live ? "ongoing" : null;
            }
            if (call == null) {
                if ((n.flags & Notification.FLAG_FOREGROUND_SERVICE) != 0) return null;
                if (Store.skipOngoing(c) && (n.flags & Notification.FLAG_ONGOING_EVENT) != 0) return null;
            }
            Bundle e = n.extras;
            String title = cs(e.getCharSequence(Notification.EXTRA_TITLE_BIG));
            if (title.isEmpty()) title = cs(e.getCharSequence(Notification.EXTRA_TITLE));
            String text = cs(e.getCharSequence(Notification.EXTRA_BIG_TEXT));
            if (text.isEmpty()) text = cs(e.getCharSequence(Notification.EXTRA_TEXT));

            CharSequence[] lines = e.getCharSequenceArray(Notification.EXTRA_TEXT_LINES);
            if (lines != null && lines.length > 0) {
                StringBuilder sb = new StringBuilder();
                for (CharSequence l : lines) {
                    if (sb.length() > 0) sb.append('\n');
                    sb.append(cs(l));
                }
                text = sb.toString();
            }
            Parcelable[] msgs = e.getParcelableArray(Notification.EXTRA_MESSAGES);
            if (msgs != null && msgs.length > 0) {
                StringBuilder sb = new StringBuilder();
                for (int i = Math.max(0, msgs.length - 6); i < msgs.length; i++) {
                    if (!(msgs[i] instanceof Bundle)) continue;
                    Bundle mb = (Bundle) msgs[i];
                    String who = cs(mb.getCharSequence("sender"));
                    if (who.isEmpty() && Build.VERSION.SDK_INT >= 28) {
                        Object p = mb.getParcelable("sender_person");
                        if (p instanceof Person) who = cs(((Person) p).getName());
                    }
                    String body = cs(mb.getCharSequence("text"));
                    if (body.isEmpty()) continue;
                    if (sb.length() > 0) sb.append('\n');
                    if (!who.isEmpty()) sb.append(who).append(": ");
                    sb.append(body);
                }
                if (sb.length() > 0) text = sb.toString();
            }
            if (title.isEmpty() && text.isEmpty() && call == null) return null;

            JSONObject j = new JSONObject();
            j.put("key", sbn.getKey()).put("pkg", sbn.getPackageName()).put("app", label(sbn.getPackageName(), appInfo(n)))
                    .put("title", title).put("text", text).put("sub", cs(e.getCharSequence(Notification.EXTRA_SUB_TEXT)))
                    .put("when", sbn.getPostTime()).put("clearable", sbn.isClearable());
            JSONArray acts = new JSONArray();
            if (n.actions != null) for (int i = 0; i < n.actions.length; i++) {
                Notification.Action a = n.actions[i];
                if (a == null || a.title == null) continue;
                boolean reply = false;
                RemoteInput[] ri = a.getRemoteInputs();
                if (ri != null) for (RemoteInput r : ri) if (r.getAllowFreeFormInput()) reply = true;
                String name = a.title.toString();
                // when Android hides the text it also blanks the button names; the button type stays
                if (name.isEmpty() && Build.VERSION.SDK_INT >= 28 && a.getSemanticAction() == Notification.Action.SEMANTIC_ACTION_MARK_AS_READ) name = "Mark as read";
                acts.put(new JSONObject().put("i", i).put("title", name).put("reply", reply));
            }
            if (call != null) {
                j.put("call", call);
                // CallStyle keeps Answer / Decline in extras, not in the action list
                if (!hasTitle(acts, "answer") && e.getParcelable("android.answerIntent") != null)
                    acts.put(new JSONObject().put("i", -1).put("title", "Answer").put("reply", false));
                if (!hasTitle(acts, "decline")) {
                    if (e.getParcelable("android.declineIntent") != null) acts.put(new JSONObject().put("i", -2).put("title", "Decline").put("reply", false));
                    else if (e.getParcelable("android.hangUpIntent") != null) acts.put(new JSONObject().put("i", -3).put("title", "Decline").put("reply", false));
                }
            }
            j.put("actions", acts);
            return j;
        } catch (Exception ex) {
            return null;
        }
    }

    private static boolean hasTitle(JSONArray acts, String word) {
        for (int i = 0; i < acts.length(); i++) {
            JSONObject a = acts.optJSONObject(i);
            if (a != null && a.optString("title").toLowerCase().contains(word)) return true;
        }
        return false;
    }

    static String label(String pkg, ApplicationInfo hint) {
        synchronized (labels) {
            String l = labels.get(pkg);
            if (l != null) return l;
            PackageManager pm = app.getPackageManager();
            try {
                ApplicationInfo ai = pm.getApplicationInfo(pkg, 0);
                l = pm.getApplicationLabel(ai).toString();
            } catch (Exception e) {
                l = null;
            }
            if (l == null && hint != null) try {
                l = pm.getApplicationLabel(hint).toString();
            } catch (Exception ignored) {
            }
            if (l == null) {
                // fall back to a readable part of the package name
                String[] parts = pkg.split("\\.");
                l = parts.length > 0 ? parts[parts.length - 1] : pkg;
                if (!l.isEmpty()) l = Character.toUpperCase(l.charAt(0)) + l.substring(1);
                return l; // do not cache; it may work later
            }
            labels.put(pkg, l);
            return l;
        }
    }

    /** Most notifications carry the ApplicationInfo of the posting app in their extras. */
    static ApplicationInfo appInfo(Notification n) {
        try {
            Object o = n.extras.get("android.appInfo");
            return o instanceof ApplicationInfo ? (ApplicationInfo) o : null;
        } catch (Exception e) {
            return null;
        }
    }

    /** App icon as base64 PNG (64 px), cached. */
    static String icon(String pkg) {
        synchronized (icons) {
            if (icons.containsKey(pkg)) return icons.get(pkg);
            String r = null;
            try {
                Drawable d = app.getPackageManager().getApplicationIcon(pkg);
                Bitmap bm = Bitmap.createBitmap(64, 64, Bitmap.Config.ARGB_8888);
                Canvas cv = new Canvas(bm);
                d.setBounds(0, 0, 64, 64);
                d.draw(cv);
                ByteArrayOutputStream bo = new ByteArrayOutputStream();
                bm.compress(Bitmap.CompressFormat.PNG, 100, bo);
                r = Crypto.b64(bo.toByteArray());
            } catch (Exception ignored) {
            }
            icons.put(pkg, r);
            return r;
        }
    }

    // ---------- commands from the PC ----------

    static String doAction(String key, int idx, String text) {
        Listener l = listener;
        if (l == null) return "Notification access is off on the phone.";
        try {
            StatusBarNotification[] arr = l.getActiveNotifications(new String[]{key});
            if (arr == null || arr.length == 0) return "This notification is gone from the phone.";
            Notification n = arr[0].getNotification();
            if (idx < 0) {
                String k = idx == -1 ? "android.answerIntent" : idx == -2 ? "android.declineIntent" : "android.hangUpIntent";
                Object pi = n.extras.getParcelable(k);
                if (!(pi instanceof PendingIntent)) return "This action is gone.";
                ((PendingIntent) pi).send();
                return null;
            }
            if (n.actions == null || idx >= n.actions.length) return "This action is gone.";
            Notification.Action a = n.actions[idx];
            RemoteInput[] ri = a.getRemoteInputs();
            if (text != null && ri != null && ri.length > 0) {
                Intent fill = new Intent();
                Bundle res = new Bundle();
                for (RemoteInput r : ri) res.putCharSequence(r.getResultKey(), text);
                RemoteInput.addResultsToIntent(ri, fill, res);
                a.actionIntent.send(app, 0, fill);
            } else {
                a.actionIntent.send();
            }
            return null;
        } catch (PendingIntent.CanceledException e) {
            return "The app on the phone did not accept the action.";
        } catch (Exception e) {
            return "Error: " + e.getMessage();
        }
    }

    /** Puts text from the PC on the phone clipboard (writing is allowed in the background). */
    static void setClipboard(String text) {
        Context c = app;
        if (c == null || text == null || text.isEmpty()) return;
        new android.os.Handler(android.os.Looper.getMainLooper()).post(() -> {
            try {
                android.content.ClipboardManager cm = c.getSystemService(android.content.ClipboardManager.class);
                cm.setPrimaryClip(android.content.ClipData.newPlainText("PhoneSync", text));
            } catch (Exception ignored) {
            }
        });
    }

    static void dismiss(String key) {
        Listener l = listener;
        if (key.startsWith("sms:")) {
            synchronized (smsItems) {
                for (int i = smsItems.size() - 1; i >= 0; i--)
                    if (key.equals(smsItems.get(i).optString("key"))) smsItems.remove(i);
            }
            return;
        }
        if (l != null) try {
            l.cancelNotification(key);
        } catch (Exception ignored) {
        }
    }
}
