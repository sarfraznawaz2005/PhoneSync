package com.phonesync.app;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.media.AudioAttributes;
import android.media.AudioManager;
import android.media.MediaPlayer;
import android.media.RingtoneManager;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;
import android.os.VibrationEffect;
import android.os.Vibrator;

/**
 * "Find my phone": rings loudly on the alarm sound stream (plays in silent mode), vibrates,
 * and stops after 60 seconds, from the notification's Stop button, when the app opens, or from the PC.
 */
final class Ringer {
    static final String ACTION_STOP = "com.phonesync.app.STOP_RING";
    private static final String CH_RING = "ring";
    private static final int ID_RING = 3;
    private static final long MAX_MS = 60_000;

    private static final Handler main = new Handler(Looper.getMainLooper());
    private static MediaPlayer player;
    private static int savedVolume = -1;
    private static final Runnable autoStop = () -> stop(Hub.app);

    private Ringer() {
    }

    static void start(Context c) {
        if (c == null) return;
        main.post(() -> {
            if (player != null) return;
            try {
                AudioManager am = c.getSystemService(AudioManager.class);
                savedVolume = am.getStreamVolume(AudioManager.STREAM_ALARM);
                am.setStreamVolume(AudioManager.STREAM_ALARM, am.getStreamMaxVolume(AudioManager.STREAM_ALARM), 0);
            } catch (Exception e) {
                savedVolume = -1;   // some phones refuse in Do Not Disturb: ring at the current volume
            }
            try {
                Uri uri = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_ALARM);
                if (uri == null) uri = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE);
                MediaPlayer mp = new MediaPlayer();
                mp.setAudioAttributes(new AudioAttributes.Builder()
                        .setUsage(AudioAttributes.USAGE_ALARM)
                        .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build());
                mp.setDataSource(c, uri);
                mp.setLooping(true);
                mp.prepare();
                mp.start();
                player = mp;
            } catch (Exception e) {
                android.util.Log.i("PhoneSync", "ring failed: " + e);
            }
            try {
                Vibrator v = c.getSystemService(Vibrator.class);
                if (v != null) v.vibrate(VibrationEffect.createWaveform(new long[]{0, 800, 600}, 0));
            } catch (Exception ignored) {
            }
            notice(c);
            main.postDelayed(autoStop, MAX_MS);
        });
    }

    static void stop(Context c) {
        if (c == null) return;
        main.post(() -> {
            main.removeCallbacks(autoStop);
            if (player != null) {
                try {
                    player.stop();
                } catch (Exception ignored) {
                }
                player.release();
                player = null;
            }
            try {
                Vibrator v = c.getSystemService(Vibrator.class);
                if (v != null) v.cancel();
            } catch (Exception ignored) {
            }
            if (savedVolume >= 0) {
                try {
                    c.getSystemService(AudioManager.class).setStreamVolume(AudioManager.STREAM_ALARM, savedVolume, 0);
                } catch (Exception ignored) {
                }
                savedVolume = -1;
            }
            c.getSystemService(NotificationManager.class).cancel(ID_RING);
        });
    }

    private static void notice(Context c) {
        NotificationManager nm = c.getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel(CH_RING, "Find my phone", NotificationManager.IMPORTANCE_HIGH));
        PendingIntent stop = PendingIntent.getService(c, 7,
                new Intent(c, SyncService.class).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE);
        Notification n = new Notification.Builder(c, CH_RING)
                .setSmallIcon(R.drawable.ic_stat)
                .setContentTitle("Your PC is looking for this phone")
                .setContentText("Tap Stop to stop the sound.")
                .setOngoing(true)
                .setContentIntent(stop)
                .addAction(new Notification.Action.Builder(null, "Stop", stop).build())
                .build();
        nm.notify(ID_RING, n);
    }
}
