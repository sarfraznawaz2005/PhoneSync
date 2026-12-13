package com.phonesync.app;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.provider.MediaStore;
import android.webkit.MimeTypeMap;

import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStream;
import java.security.MessageDigest;

/**
 * Saves a file sent from the PC (dropped on the PC window) in the phone's Downloads folder.
 * Android 10+: through MediaStore (no permission needed). Android 8-9: the app's own Downloads folder.
 * The file is checked with SHA-256; a damaged file is deleted.
 */
final class FileReceive {
    static final long MAX_SIZE = 2L << 30;   // 2 GB
    private static final String CH_FILES = "files";

    static final class Job {
        String id, name, mime;
        long size, written;
        Uri uri;      // Android 10+
        File file;    // Android 8-9
        OutputStream out;
        MessageDigest md;
    }

    /** Keeps only a plain file name (no folders, no odd characters). */
    private static String cleanName(String n) {
        if (n == null) n = "";
        n = n.replace('\\', '/');
        n = n.substring(n.lastIndexOf('/') + 1).replaceAll("[\\x00-\\x1f:*?\"<>|]", "_").trim();
        if (n.isEmpty() || n.equals(".") || n.equals("..")) n = "file";
        return n.length() > 120 ? n.substring(n.length() - 120) : n;
    }

    private static String mimeOf(String name) {
        int dot = name.lastIndexOf('.');
        String ext = dot < 0 ? "" : name.substring(dot + 1).toLowerCase();
        String m = MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext);
        return m == null ? "application/octet-stream" : m;
    }

    static Job start(Context c, String id, String name, long size) throws Exception {
        if (size < 0 || size > MAX_SIZE) throw new Exception("The file is larger than 2 GB.");
        Job j = new Job();
        j.id = id;
        j.name = cleanName(name);
        j.mime = mimeOf(j.name);
        j.size = size;
        j.md = MessageDigest.getInstance("SHA-256");
        if (Build.VERSION.SDK_INT >= 29) {
            ContentValues v = new ContentValues();
            v.put(MediaStore.MediaColumns.DISPLAY_NAME, j.name);
            v.put(MediaStore.MediaColumns.MIME_TYPE, j.mime);
            v.put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS);
            v.put(MediaStore.MediaColumns.IS_PENDING, 1);   // hidden from other apps until complete
            j.uri = c.getContentResolver().insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, v);
            if (j.uri == null) throw new Exception("Android did not allow a new file in Downloads.");
            j.out = c.getContentResolver().openOutputStream(j.uri);
        } else {
            File dir = c.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS);
            if (dir == null) throw new Exception("No storage available.");
            dir.mkdirs();
            File f = new File(dir, j.name);
            String base = j.name, ext = "";
            int dot = base.lastIndexOf('.');
            if (dot > 0) { ext = base.substring(dot); base = base.substring(0, dot); }
            for (int i = 1; f.exists(); i++) f = new File(dir, base + " (" + i + ")" + ext);
            j.file = f;
            j.out = new FileOutputStream(f);
        }
        if (j.out == null) throw new Exception("Could not open the file for writing.");
        return j;
    }

    static void chunk(Job j, byte[] b) throws Exception {
        if (j.written + b.length > j.size) throw new Exception("More data than expected.");
        j.out.write(b);
        j.md.update(b);
        j.written += b.length;
    }

    /** Checks the file and makes it visible. Returns null when saved, else a message. */
    static String finish(Context c, Job j, String sha256) {
        try {
            j.out.close();
            j.out = null;
            if (j.written != j.size || !hex(j.md.digest()).equalsIgnoreCase(sha256)) {
                abort(c, j);
                return "The file arrived damaged. Please try again.";
            }
            Uri open;
            if (j.uri != null) {
                ContentValues v = new ContentValues();
                v.put(MediaStore.MediaColumns.IS_PENDING, 0);
                c.getContentResolver().update(j.uri, v, null, null);
                open = j.uri;
            } else {
                open = null;   // Android 8-9: app folder files cannot be opened by other apps without a FileProvider
            }
            notifySaved(c, j, open);
            return null;
        } catch (Exception e) {
            abort(c, j);
            return "Could not save the file: " + e.getMessage();
        }
    }

    static void abort(Context c, Job j) {
        if (j == null) return;
        try { if (j.out != null) j.out.close(); } catch (Exception ignored) { }
        try {
            if (j.uri != null) c.getContentResolver().delete(j.uri, null, null);
            if (j.file != null) j.file.delete();
        } catch (Exception ignored) { }
    }

    /** Where the file is, in words for the PC message. */
    static String where(Job j) {
        return j.uri != null ? "Downloads" : "PhoneSync's Downloads folder (Android/data/com.phonesync.app/files/Download)";
    }

    private static void notifySaved(Context c, Job j, Uri open) {
        try {
            NotificationManager nm = c.getSystemService(NotificationManager.class);
            nm.createNotificationChannel(new NotificationChannel(CH_FILES, "Files from PC", NotificationManager.IMPORTANCE_DEFAULT));
            Notification.Builder b = new Notification.Builder(c, CH_FILES)
                    .setSmallIcon(R.drawable.ic_stat)
                    .setContentTitle("File from PC: " + j.name)
                    .setContentText(open != null ? "Saved in Downloads. Tap to open." : "Saved in " + where(j) + ".")
                    .setAutoCancel(true);
            if (open != null) {
                Intent view = new Intent(Intent.ACTION_VIEW).setDataAndType(open, j.mime)
                        .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
                int rc = j.id.hashCode();
                b.setContentIntent(PendingIntent.getActivity(c, rc, Intent.createChooser(view, "Open with").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                        PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE));
            }
            nm.notify(2000 + Math.abs(j.id.hashCode() % 1000), b.build());
        } catch (Exception ignored) {
        }
    }

    private static String hex(byte[] b) {
        StringBuilder s = new StringBuilder();
        for (byte x : b) s.append(String.format("%02x", x));
        return s.toString();
    }
}
