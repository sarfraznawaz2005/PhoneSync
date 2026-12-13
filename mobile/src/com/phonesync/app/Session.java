package com.phonesync.app;

import android.content.Context;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.Closeable;
import java.io.InputStream;
import java.io.OutputStream;
import java.security.MessageDigest;
import java.util.HashSet;
import java.util.Set;

/** One connected PC. Runs on its own thread. */
final class Session implements Runnable {
    final Chan ch;
    final String transport;
    final Context ctx;
    volatile boolean paired;
    volatile long lastRecv = System.currentTimeMillis();
    private final Set<String> sentIcons = new HashSet<>();

    // pairing state
    private byte[] commit, nPhone;
    volatile String sas;
    private int attempts;

    Session(Context c, InputStream in, OutputStream out, Closeable conn, String transport) {
        ctx = c.getApplicationContext();
        ch = new Chan(in, out, conn);
        this.transport = transport;
    }

    String peerName() {
        return ch.peerName;
    }

    @Override
    public void run() {
        Hub.sessions.add(this);
        try {
            ch.handshake(Crypto.Identity.get(ctx), Hub.deviceName());
            paired = Store.isPaired(ctx, ch.peerId);
            ch.send(new JSONObject().put("t", "welcome").put("paired", paired).put("transport", transport));
            if (paired) sendAll();
            while (true) {
                JSONObject m = ch.recv();
                lastRecv = System.currentTimeMillis();
                handle(m);
            }
        } catch (Exception e) {
            android.util.Log.i("PhoneSync", "session ended: " + e);
        } finally {
            close();
        }
    }

    void close() {
        Hub.sessions.remove(this);
        if (Hub.pendingPair == this) {
            Hub.pendingPair = null;
            SyncService.pairNotice(ctx, null);
        }
        ch.close();
    }

    void sendQuiet(JSONObject m) {
        try {
            if ("posted".equals(m.optString("t"))) sendIconFor(m.optJSONObject("n"));
            if ("list".equals(m.optString("t"))) {
                JSONArray items = m.optJSONArray("items");
                if (items != null) for (int i = 0; i < items.length(); i++) sendIconFor(items.optJSONObject(i));
            }
            ch.send(m);
        } catch (Exception e) {
            close();
        }
    }

    private void sendIconFor(JSONObject n) throws Exception {
        if (n == null) return;
        String pkg = n.optString("pkg");
        synchronized (sentIcons) {
            if (pkg.isEmpty() || sentIcons.contains(pkg)) return;
            sentIcons.add(pkg);
        }
        String png = Hub.icon(pkg);
        if (png != null) ch.send(new JSONObject().put("t", "icon").put("pkg", pkg).put("png", png));
    }

    private void sendAll() throws Exception {
        ch.send(Hub.info());
        JSONObject list = Hub.fullList();
        JSONArray items = list.optJSONArray("items");
        if (items != null) for (int i = 0; i < items.length(); i++) sendIconFor(items.optJSONObject(i));
        ch.send(list);
    }

    private void handle(JSONObject m) throws Exception {
        String t = m.optString("t");
        switch (t) {
            case "ping":
                ch.send(new JSONObject().put("t", "pong"));
                return;
            case "pair1":
                commit = Crypto.unb64(m.getString("c"));
                nPhone = Crypto.random(32);
                ch.send(new JSONObject().put("t", "pair2").put("n", Crypto.b64(nPhone)));
                return;
            case "pair3": {
                if (commit == null) return;
                byte[] nPc = Crypto.unb64(m.getString("n"));
                if (!MessageDigest.isEqual(Crypto.sha256(nPc), commit)) throw new Exception("commit mismatch");
                sas = Crypto.sas(nPc, nPhone, ch.transcript);
                attempts = 0;
                Session old = Hub.pendingPair;
                if (old != null && old != this) old.close();
                Hub.pendingPair = this;
                SyncService.pairNotice(ctx, ch.peerName);
                return;
            }
        }
        if (!paired) return;
        switch (t) {
            case "sync":
                sendAll();
                break;
            case "action": {
                String err = Hub.doAction(m.getString("key"), m.getInt("i"), m.has("text") ? m.getString("text") : null);
                ch.send(new JSONObject().put("t", "result").put("ok", err == null).put("msg", err == null ? "Sent" : err)
                        .put("key", m.getString("key")));
                break;
            }
            case "dismiss":
                Hub.dismiss(m.getString("key"));
                break;
            case "info":
                ch.send(Hub.info());
                break;
            case "clip":
                Hub.setClipboard(m.optString("text"));
                break;
            case "ring":
                Ringer.start(ctx);
                break;
            case "stopRing":
                Ringer.stop(ctx);
                break;
        }
    }

    /** Called from the phone UI when the user types the code. Returns null when OK, else a message. */
    synchronized String submitCode(String code) {
        if (sas == null) return "No pairing in progress.";
        if (sas.equals(code.trim())) {
            Store.addPaired(ctx, ch.peerId, ch.peerName);
            paired = true;
            sas = null;
            Hub.pendingPair = null;
            SyncService.pairNotice(ctx, null);
            new Thread(() -> {
                try {
                    ch.send(new JSONObject().put("t", "paired"));
                    sendAll();
                } catch (Exception e) {
                    close();
                }
            }).start();
            return null;
        }
        attempts++;
        if (attempts >= 3) {
            new Thread(() -> {
                try {
                    ch.send(new JSONObject().put("t", "pairFail"));
                } catch (Exception ignored) {
                }
                close();
            }).start();
            return "Wrong code 3 times. Pairing stopped. Start again on the PC.";
        }
        return "Wrong code. Try again.";
    }
}
