package com.phonesync.app;

import android.Manifest;
import android.app.Activity;
import android.content.ComponentName;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Typeface;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.provider.Settings;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/** Setup screen: permissions, connection info, pairing code entry, paired PCs. */
public class MainActivity extends Activity {
    private final Handler ui = new Handler(Looper.getMainLooper());
    private LinearLayout root;
    private TextView status;
    private LinearLayout pairBox, pairedList;
    private TextView pairLabel;
    private EditText codeInput;
    private Button btnAccess, btnBt, btnBattery, btnNotif;
    private CheckBox smsBox, ongoingBox;
    private String lastRender = "";

    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        Hub.app = getApplicationContext();
        ScrollView sv = new ScrollView(this);
        root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        int p = dp(16);
        root.setPadding(p, p, p, p);
        sv.addView(root);
        setContentView(sv);
        sv.setFitsSystemWindows(true);

        TextView title = text("PhoneSync", 24, true);
        root.addView(title);
        root.addView(text("Shows this phone's notifications on your PC.", 14, false));

        // pairing box (shown only while a PC waits)
        pairBox = card();
        pairLabel = text("", 16, true);
        pairBox.addView(pairLabel);
        codeInput = new EditText(this);
        codeInput.setInputType(InputType.TYPE_CLASS_NUMBER);
        codeInput.setHint("6-digit code from PC");
        codeInput.setTextSize(22);
        codeInput.setGravity(Gravity.CENTER);
        pairBox.addView(codeInput);
        LinearLayout row = new LinearLayout(this);
        Button ok = button("Pair", v -> submitCode());
        Button cancel = button("Cancel", v -> {
            Session s = Hub.pendingPair;
            if (s != null) s.close();
            refresh();
        });
        row.addView(ok, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));
        row.addView(cancel, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));
        pairBox.addView(row);
        root.addView(pairBox);

        root.addView(header("Status"));
        status = text("", 15, false);
        status.setTextIsSelectable(true);
        root.addView(status);

        root.addView(header("Setup"));
        btnAccess = button("1. Allow notification access", v -> openListenerSettings());
        root.addView(btnAccess);
        root.addView(small("If Android says \"Restricted setting\": open App info for PhoneSync, tap the ⋮ menu (top right), tap \"Allow restricted settings\", then try again."));
        btnNotif = button("2. Allow PhoneSync to show notifications", v -> {
            if (Build.VERSION.SDK_INT >= 33) requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 1);
        });
        root.addView(btnNotif);
        btnBattery = button("3. Let PhoneSync run in background", v -> askBattery());
        root.addView(btnBattery);
        btnBt = button("4. Allow Bluetooth (only for Bluetooth connection)", v -> {
            if (Build.VERSION.SDK_INT >= 31) requestPermissions(new String[]{Manifest.permission.BLUETOOTH_CONNECT}, 2);
        });
        root.addView(btnBt);

        root.addView(header("Clipboard"));
        root.addView(button("Send clipboard to PC", v ->
                android.widget.Toast.makeText(this, ShareActivity.sendToPc(readClipboard()), android.widget.Toast.LENGTH_SHORT).show()));
        root.addView(small("PC to phone works by itself (turn it on in the PC app's Settings). Phone to PC: tap this button, or select text and use Share › PhoneSync."));

        root.addView(header("Options"));
        ongoingBox = new CheckBox(this);
        ongoingBox.setText("Skip ongoing notifications (music, downloads, timers)");
        ongoingBox.setChecked(Store.skipOngoing(this));
        ongoingBox.setOnCheckedChangeListener((v, on) -> Store.setSkipOngoing(this, on));
        root.addView(ongoingBox);
        smsBox = new CheckBox(this);
        smsBox.setText("Read SMS directly (shows full SMS text and OTPs on PC)");
        smsBox.setChecked(Store.smsOtp(this));
        smsBox.setOnCheckedChangeListener((v, on) -> {
            Store.setSmsOtp(this, on);
            if (on && checkSelfPermission(Manifest.permission.RECEIVE_SMS) != PackageManager.PERMISSION_GRANTED)
                requestPermissions(new String[]{Manifest.permission.RECEIVE_SMS}, 3);
        });
        root.addView(smsBox);
        root.addView(small("Turn this on if SMS text shows as \"hidden\" on the PC. Android 15 and later hide SMS text and OTPs from notification apps. Received SMS are then sent to your paired PC with their full text."));

        root.addView(header("Paired PCs"));
        pairedList = new LinearLayout(this);
        pairedList.setOrientation(LinearLayout.VERTICAL);
        root.addView(pairedList);

        root.addView(header("How to connect"));
        root.addView(small("Wi-Fi: PC and phone on the same Wi-Fi. In the PC app, click Connect and pick this phone.\n\n"
                + "USB: turn on Developer options > USB debugging. Plug in the cable. In the PC app pick USB.\n\n"
                + "Bluetooth: pair the phone with the PC in Windows Bluetooth settings first. Then pick Bluetooth in the PC app."));

        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 1);
        try {
            SyncService.start(this);
        } catch (Exception e) {
            Toast.makeText(this, "Could not start: " + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        Ringer.stop(this);   // opening the app stops "Find my phone"
        lastRender = "";
        tick.run();
    }

    @Override
    protected void onPause() {
        super.onPause();
        ui.removeCallbacks(tick);
    }

    private final Runnable tick = new Runnable() {
        @Override
        public void run() {
            refresh();
            ui.postDelayed(this, 1500);
        }
    };

    private void refresh() {
        boolean access = listenerAllowed();
        boolean btOk = Build.VERSION.SDK_INT < 31 || checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED;
        boolean notifOk = Build.VERSION.SDK_INT < 33 || checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED;
        PowerManager pm = getSystemService(PowerManager.class);
        boolean battOk = pm != null && pm.isIgnoringBatteryOptimizations(getPackageName());

        StringBuilder s = new StringBuilder();
        s.append("Notification access: ").append(access ? "Allowed ✓" : "NOT allowed ✗").append('\n');
        s.append("Service: ").append(SyncService.running ? "Running ✓" : "Stopped").append('\n');
        List<String> ips = SyncService.ipAddresses();
        s.append("Wi-Fi address: ").append(ips.isEmpty() ? "none" : String.join(", ", ips))
                .append("  port ").append(SyncService.TCP_PORT).append('\n');
        s.append("Bluetooth: ").append(SyncService.btState).append('\n');
        try {
            s.append("Phone ID: ").append(Crypto.fingerprint(Crypto.Identity.get(this).pubRaw)).append('\n');
        } catch (Exception ignored) {
        }
        List<String> conn = new ArrayList<>();
        for (Session x : Hub.sessions) if (x.paired) conn.add(x.peerName() + " (" + x.transport + ")");
        s.append("Connected PCs: ").append(conn.isEmpty() ? "none" : String.join(", ", conn));
        status.setText(s.toString());

        btnAccess.setVisibility(access ? View.GONE : View.VISIBLE);
        btnNotif.setVisibility(notifOk ? View.GONE : View.VISIBLE);
        btnBattery.setVisibility(battOk ? View.GONE : View.VISIBLE);
        btnBt.setVisibility(btOk ? View.GONE : View.VISIBLE);

        Session pend = Hub.pendingPair;
        if (pend != null && pend.sas != null) {
            pairLabel.setText("Pair with \"" + pend.peerName() + "\"?\nType the code that the PC shows.");
            pairBox.setVisibility(View.VISIBLE);
        } else {
            pairBox.setVisibility(View.GONE);
        }

        Map<String, String> paired = Store.paired(this);
        String sig = paired.toString();
        if (!sig.equals(lastRender)) {
            lastRender = sig;
            pairedList.removeAllViews();
            if (paired.isEmpty()) pairedList.addView(small("No PC is paired yet."));
            for (Map.Entry<String, String> e : paired.entrySet()) {
                LinearLayout r = new LinearLayout(this);
                r.setGravity(Gravity.CENTER_VERTICAL);
                TextView t = text(e.getValue(), 15, false);
                r.addView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1));
                String id = e.getKey();
                r.addView(button("Forget", v -> {
                    Store.removePaired(this, id);
                    for (Session x : Hub.sessions)
                        if (x.ch.peerId != null && Crypto.b64(x.ch.peerId).equals(id)) x.close();
                    refresh();
                }));
                pairedList.addView(r);
            }
        }
    }

    private void submitCode() {
        Session s = Hub.pendingPair;
        if (s == null) {
            Toast.makeText(this, "The PC is no longer waiting.", Toast.LENGTH_SHORT).show();
            return;
        }
        String err = s.submitCode(codeInput.getText().toString());
        codeInput.setText("");
        Toast.makeText(this, err == null ? "Paired ✓" : err, Toast.LENGTH_LONG).show();
        refresh();
    }

    private boolean listenerAllowed() {
        String flat = Settings.Secure.getString(getContentResolver(), "enabled_notification_listeners");
        ComponentName me = new ComponentName(this, Listener.class);
        return flat != null && flat.contains(me.flattenToString());
    }

    private void openListenerSettings() {
        try {
            startActivity(new Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS));
        } catch (Exception e) {
            startActivity(new Intent(Settings.ACTION_SETTINGS));
        }
    }

    private void askBattery() {
        try {
            Intent i = new Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS);
            i.setData(Uri.parse("package:" + getPackageName()));
            startActivity(i);
        } catch (Exception e) {
            startActivity(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS));
        }
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] perms, int[] res) {
        if (code == 3 && (res.length == 0 || res[0] != PackageManager.PERMISSION_GRANTED)) {
            Toast.makeText(this, "SMS permission was not given. If it is greyed out, use \"Allow restricted settings\" in App info.", Toast.LENGTH_LONG).show();
            smsBox.setChecked(false);
        }
        refresh();
    }

    // ---------- tiny UI helpers ----------
    /** Readable only while this screen is in front (Android 10+). */
    private CharSequence readClipboard() {
        try {
            android.content.ClipboardManager cm = getSystemService(android.content.ClipboardManager.class);
            android.content.ClipData cd = cm.getPrimaryClip();
            if (cd == null || cd.getItemCount() == 0) return null;
            return cd.getItemAt(0).coerceToText(this);
        } catch (Exception e) {
            return null;
        }
    }

    private int dp(int v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }

    private TextView text(String s, int sp, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(sp);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        t.setPadding(0, dp(4), 0, dp(4));
        return t;
    }

    private TextView small(String s) {
        TextView t = text(s, 13, false);
        t.setAlpha(0.75f);
        return t;
    }

    private TextView header(String s) {
        TextView t = text(s, 18, true);
        t.setPadding(0, dp(18), 0, dp(6));
        return t;
    }

    private Button button(String s, View.OnClickListener l) {
        Button b = new Button(this);
        b.setText(s);
        b.setAllCaps(false);
        b.setOnClickListener(l);
        return b;
    }

    private LinearLayout card() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setPadding(dp(12), dp(12), dp(12), dp(12));
        l.setBackgroundColor(0x332563EB);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.topMargin = dp(12);
        l.setLayoutParams(lp);
        return l;
    }
}
