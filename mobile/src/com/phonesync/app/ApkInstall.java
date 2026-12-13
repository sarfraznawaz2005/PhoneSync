package com.phonesync.app;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.os.Build;

import org.json.JSONObject;

import java.io.OutputStream;
import java.security.MessageDigest;

/**
 * Installs an APK sent from the PC (dropped on the PC window).
 * The file is written straight into an Android PackageInstaller session, checked with SHA-256,
 * then committed. Android always asks the user to tap Install; this class shows that screen
 * (or a notification to open it when Android blocks screens from the background).
 * Also the receiver for the install result.
 */
public final class ApkInstall extends BroadcastReceiver {
    static final long MAX_SIZE = 1L << 30;   // 1 GB
    private static final String CH_INSTALL = "install";

    /** One transfer in progress. */
    static final class Job {
        String id, name;
        long size, written;
        int sessionId;
        PackageInstaller.Session session;
        OutputStream out;
        MessageDigest md;
    }

    static Job start(Context c, String id, String name, long size) throws Exception {
        if (size <= 0 || size > MAX_SIZE) throw new Exception("The file is empty or larger than 1 GB.");
        PackageInstaller pi = c.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams p = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        p.setSize(size);
        Job j = new Job();
        j.id = id;
        j.name = name == null || name.isEmpty() ? "app.apk" : name;
        j.size = size;
        j.sessionId = pi.createSession(p);
        j.session = pi.openSession(j.sessionId);
        j.out = j.session.openWrite("base.apk", 0, size);
        j.md = MessageDigest.getInstance("SHA-256");
        return j;
    }

    static void chunk(Job j, byte[] b) throws Exception {
        if (j.written + b.length > j.size) throw new Exception("More data than expected.");
        j.out.write(b);
        j.md.update(b);
        j.written += b.length;
    }

    /** Checks the file and asks Android to install it. Returns null when the install screen is on its way, else a message. */
    static String finish(Context c, Job j, String sha256) {
        try {
            j.session.fsync(j.out);
            j.out.close();
            j.out = null;
            if (j.written != j.size || !hex(j.md.digest()).equalsIgnoreCase(sha256)) {
                abort(j);
                return "The file arrived damaged. Please try again.";
            }
            Intent i = new Intent(c, ApkInstall.class).putExtra("name", j.name).putExtra("sid", j.sessionId);
            int flags = PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0);
            PendingIntent pi = PendingIntent.getBroadcast(c, j.sessionId, i, flags);
            j.session.commit(pi.getIntentSender());
            j.session.close();
            return null;
        } catch (Exception e) {
            abort(j);
            return "Could not install: " + e.getMessage();
        }
    }

    static void abort(Job j) {
        if (j == null) return;
        try { if (j.out != null) j.out.close(); } catch (Exception ignored) { }
        try { j.session.abandon(); } catch (Exception ignored) { }
    }

    private static String hex(byte[] b) {
        StringBuilder s = new StringBuilder();
        for (byte x : b) s.append(String.format("%02x", x));
        return s.toString();
    }

    private static void tellPc(boolean ok, String msg) {
        try {
            Hub.broadcast(new JSONObject().put("t", "result").put("ok", ok).put("msg", msg));
        } catch (Exception ignored) {
        }
    }

    /** Install status from Android. */
    @Override
    public void onReceive(Context c, Intent i) {
        int status = i.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
        String name = i.getStringExtra("name");
        int sid = i.getIntExtra("sid", 0);
        int nid = 1000 + Math.abs(sid % 1000);
        NotificationManager nm = c.getSystemService(NotificationManager.class);
        if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            Intent confirm = i.getParcelableExtra(Intent.EXTRA_INTENT);
            if (confirm == null) return;
            confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            // a notification always works; opening the screen directly works only when Android allows it
            nm.createNotificationChannel(new NotificationChannel(CH_INSTALL, "App installs from PC", NotificationManager.IMPORTANCE_HIGH));
            PendingIntent tap = PendingIntent.getActivity(c, nid, confirm, PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
            Notification n = new Notification.Builder(c, CH_INSTALL)
                    .setSmallIcon(R.drawable.ic_stat)
                    .setContentTitle("Install " + name + "?")
                    .setContentText("Tap here to install the app sent from your PC.")
                    .setContentIntent(tap)
                    .setAutoCancel(true)
                    .build();
            nm.notify(nid, n);
            try { c.startActivity(confirm); } catch (Exception ignored) { }
            tellPc(true, "Tap Install on the phone to install " + name + ".");
        } else if (status == PackageInstaller.STATUS_SUCCESS) {
            nm.cancel(nid);
            tellPc(true, "Installed " + name + " on the phone.");
        } else {
            nm.cancel(nid);
            String why = i.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE);
            tellPc(false, status == PackageInstaller.STATUS_FAILURE_ABORTED ? name + " was not installed (cancelled)."
                    : name + " was not installed" + (why == null ? "." : ": " + why));
        }
    }
}
