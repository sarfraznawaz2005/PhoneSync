package com.phonesync.app;

import android.Manifest;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.bluetooth.BluetoothAdapter;
import android.bluetooth.BluetoothManager;
import android.bluetooth.BluetoothServerSocket;
import android.bluetooth.BluetoothSocket;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.PackageManager;
import android.content.pm.ServiceInfo;
import android.os.BatteryManager;
import android.os.Build;
import android.os.IBinder;
import android.net.wifi.WifiManager;

import org.json.JSONObject;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.UUID;

/** Foreground service: waits for the PC over Wi-Fi/USB (TCP) and Bluetooth (RFCOMM). */
public class SyncService extends Service {
    static final int TCP_PORT = 47800;
    static final int UDP_PORT = 47801;
    static final UUID BT_UUID = UUID.fromString("6b1f3a52-5c3e-4d7a-9a51-2f7c0e9b4a11");
    private static final String CH_SVC = "svc", CH_PAIR = "pair";
    private static final int ID_SVC = 1, ID_PAIR = 2;

    static volatile boolean running;
    static volatile String btState = "Off";
    private volatile boolean stop;
    private ServerSocket tcp;
    private DatagramSocket udp;
    private BluetoothServerSocket bt;
    private WifiManager.WifiLock wifiLock;
    private int lastBattery = -2;
    private boolean lastCharging;

    static void start(Context c) {
        Intent i = new Intent(c, SyncService.class);
        if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i);
        else c.startService(i);
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    @Override
    public void onCreate() {
        super.onCreate();
        Hub.app = getApplicationContext();
        NotificationManager nm = getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel(CH_SVC, "Connection", NotificationManager.IMPORTANCE_MIN));
        NotificationChannel pc = new NotificationChannel(CH_PAIR, "Pairing requests", NotificationManager.IMPORTANCE_HIGH);
        nm.createNotificationChannel(pc);
        Notification n = new Notification.Builder(this, CH_SVC)
                .setSmallIcon(R.drawable.ic_stat)
                .setContentTitle("PhoneSync is ready")
                .setContentText("Your PC can connect to this phone.")
                .setContentIntent(openApp(this))
                .setOngoing(true)
                .build();
        if (Build.VERSION.SDK_INT >= 29)
            startForeground(ID_SVC, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE);
        else startForeground(ID_SVC, n);
        // keep Wi-Fi out of power save, or the PC cannot reach the phone while the screen is off
        // (Android 14+ applies this only while the screen is on)
        WifiManager wm = (WifiManager) getApplicationContext().getSystemService(Context.WIFI_SERVICE);
        if (wm != null) {
            wifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "PhoneSync");
            wifiLock.setReferenceCounted(false);
            wifiLock.acquire();
        }
        running = true;
        thread(this::tcpLoop, "ps-tcp");
        thread(this::udpLoop, "ps-udp");
        thread(this::btLoop, "ps-bt");
        thread(this::watchdog, "ps-watch");
        registerReceiver(battery, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
        registerReceiver(ringer, new IntentFilter(android.media.AudioManager.RINGER_MODE_CHANGED_ACTION));
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && Ringer.ACTION_STOP.equals(intent.getAction())) Ringer.stop(this);
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        stop = true;
        running = false;
        try { unregisterReceiver(battery); } catch (Exception ignored) { }
        try { unregisterReceiver(ringer); } catch (Exception ignored) { }
        try { if (wifiLock != null) wifiLock.release(); } catch (Exception ignored) { }
        try { if (tcp != null) tcp.close(); } catch (Exception ignored) { }
        try { if (udp != null) udp.close(); } catch (Exception ignored) { }
        try { if (bt != null) bt.close(); } catch (Exception ignored) { }
        for (Session s : Hub.sessions) s.close();
        super.onDestroy();
    }

    private static void thread(Runnable r, String name) {
        Thread t = new Thread(r, name);
        t.setDaemon(true);
        t.start();
    }

    /** The ringer mode changed (on the phone or from the PC): tell the PC, so its button shows it. */
    private final BroadcastReceiver ringer = new BroadcastReceiver() {
        @Override
        public void onReceive(Context c, Intent i) {
            thread(() -> Hub.broadcast(Hub.info()), "ps-info");
        }
    };

    private final BroadcastReceiver battery = new BroadcastReceiver() {
        @Override
        public void onReceive(Context c, Intent b) {
            int lvl = b.getIntExtra(BatteryManager.EXTRA_LEVEL, -1);
            int st = b.getIntExtra(BatteryManager.EXTRA_STATUS, -1);
            boolean ch = st == BatteryManager.BATTERY_STATUS_CHARGING || st == BatteryManager.BATTERY_STATUS_FULL;
            if (lvl != lastBattery || ch != lastCharging) {
                lastBattery = lvl;
                lastCharging = ch;
                thread(() -> Hub.broadcast(Hub.info()), "ps-info");
            }
        }
    };

    // ---------- TCP: Wi-Fi and USB (adb forward arrives as localhost) ----------
    private void tcpLoop() {
        while (!stop) {
            try {
                tcp = new ServerSocket(TCP_PORT);
                while (!stop) {
                    Socket s = tcp.accept();
                    InetAddress ra = s.getInetAddress();
                    if (!(ra.isLoopbackAddress() || ra.isSiteLocalAddress() || ra.isLinkLocalAddress())) {
                        s.close(); // only local network and USB
                        continue;
                    }
                    s.setTcpNoDelay(true);
                    s.setSoTimeout(60_000);
                    String tr = s.getInetAddress().isLoopbackAddress() ? "usb" : "wifi";
                    thread(new Session(this, s.getInputStream(), s.getOutputStream(), s, tr), "ps-session");
                }
            } catch (Exception e) {
                try { if (tcp != null) tcp.close(); } catch (Exception ignored) { }
                sleep(3000);
            }
        }
    }

    // ---------- UDP: answer "where are you?" from the PC ----------
    private void udpLoop() {
        while (!stop) {
            try {
                udp = new DatagramSocket(null);
                udp.setReuseAddress(true);
                udp.setBroadcast(true);
                udp.bind(new java.net.InetSocketAddress(UDP_PORT));
                byte[] buf = new byte[512];
                while (!stop) {
                    DatagramPacket p = new DatagramPacket(buf, buf.length);
                    udp.receive(p);
                    String q = new String(p.getData(), 0, p.getLength(), StandardCharsets.UTF_8);
                    if (!q.startsWith("PHONESYNC?")) continue;
                    JSONObject r = new JSONObject();
                    r.put("name", Hub.deviceName()).put("port", TCP_PORT)
                            .put("fp", Crypto.fingerprint(Crypto.Identity.get(this).pubRaw));
                    byte[] out = ("PHONESYNC!" + r).getBytes(StandardCharsets.UTF_8);
                    udp.send(new DatagramPacket(out, out.length, p.getAddress(), p.getPort()));
                }
            } catch (Exception e) {
                try { if (udp != null) udp.close(); } catch (Exception ignored) { }
                sleep(3000);
            }
        }
    }

    // ---------- Bluetooth RFCOMM ----------
    private void btLoop() {
        while (!stop) {
            try {
                if (Build.VERSION.SDK_INT >= 31 &&
                        checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED) {
                    btState = "Needs permission";
                    sleep(5000);
                    continue;
                }
                BluetoothManager bm = getSystemService(BluetoothManager.class);
                BluetoothAdapter ad = bm == null ? null : bm.getAdapter();
                if (ad == null) {
                    btState = "Not available";
                    return;
                }
                if (!ad.isEnabled()) {
                    btState = "Bluetooth is off";
                    sleep(5000);
                    continue;
                }
                bt = ad.listenUsingRfcommWithServiceRecord("PhoneSync", BT_UUID);
                btState = "Ready";
                while (!stop) {
                    BluetoothSocket s = bt.accept();
                    thread(new Session(this, s.getInputStream(), s.getOutputStream(), s, "bluetooth"), "ps-session");
                }
            } catch (Exception e) {
                btState = "Error, retrying";
                try { if (bt != null) bt.close(); } catch (Exception ignored) { }
                sleep(5000);
            }
        }
    }

    /** Closes connections that went silent (the PC pings every 15 s). */
    private void watchdog() {
        while (!stop) {
            sleep(15_000);
            long now = System.currentTimeMillis();
            for (Session s : Hub.sessions) if (now - s.lastRecv > 60_000) s.close();
        }
    }

    private static void sleep(long ms) {
        try { Thread.sleep(ms); } catch (InterruptedException ignored) { }
    }

    static PendingIntent openApp(Context c) {
        Intent i = new Intent(c, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP);
        return PendingIntent.getActivity(c, 0, i, PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
    }

    /** Shows (pcName != null) or hides the "enter pairing code" notification. */
    static void pairNotice(Context c, String pcName) {
        NotificationManager nm = c.getSystemService(NotificationManager.class);
        if (pcName == null) {
            nm.cancel(ID_PAIR);
            return;
        }
        Notification n = new Notification.Builder(c, CH_PAIR)
                .setSmallIcon(R.drawable.ic_stat)
                .setContentTitle("Pair with " + pcName + "?")
                .setContentText("Tap here. Then type the code that your PC shows.")
                .setContentIntent(openApp(c))
                .setAutoCancel(true)
                .build();
        nm.notify(ID_PAIR, n);
        try {
            c.startActivity(new Intent(c, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP));
        } catch (Exception ignored) {
            // Android may block opening from background; the notification is enough.
        }
    }

    /** IPv4 addresses of this phone, for showing to the user. */
    /** Private IPv4 addresses the PC can reach (the server accepts only these). */
    static List<String> localIps() {
        List<String> r = new ArrayList<>();
        try {
            for (NetworkInterface ni : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!ni.isUp() || ni.isLoopback()) continue;
                for (InetAddress a : Collections.list(ni.getInetAddresses()))
                    if (a instanceof Inet4Address && a.isSiteLocalAddress()) r.add(a.getHostAddress());
            }
        } catch (Exception ignored) {
        }
        return r;
    }

    static List<String> ipAddresses() {
        List<String> r = new ArrayList<>();
        try {
            for (NetworkInterface ni : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!ni.isUp() || ni.isLoopback()) continue;
                for (InetAddress a : Collections.list(ni.getInetAddresses()))
                    if (a instanceof Inet4Address) r.add(a.getHostAddress() + " (" + ni.getName() + ")");
            }
        } catch (Exception ignored) {
        }
        return r;
    }
}
