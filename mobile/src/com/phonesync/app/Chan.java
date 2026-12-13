package com.phonesync.app;

import org.json.JSONObject;

import java.io.Closeable;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.security.KeyPair;
import java.security.PublicKey;

import javax.crypto.Cipher;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * Encrypted message channel (phone = responder).
 * Frame = 4-byte big-endian length + payload.
 * Handshake (plain JSON):
 *   PC -> {t:hi, v, name, id, e}
 *   Phone -> {t:hi, v, name, id, e, sig}   sig = ECDSA_phone("P" | T)
 *   PC -> {t:auth, sig}                    sig = ECDSA_pc("C" | T)
 *   T = SHA256("PhoneSync/1" | ePc | ePhone | idPc | idPhone)
 * Keys: Z = SHA256(ECDH(eph)), kC2P = HMAC(Z, T|"c2p"), kP2C = HMAC(Z, T|"p2c").
 * Then every frame is AES-256-GCM, nonce = 4 zero bytes + 8-byte counter per direction.
 */
final class Chan {
    static final int MAX_FRAME = 8 * 1024 * 1024;
    private final DataInputStream in;
    private final DataOutputStream out;
    private final Closeable conn;
    byte[] peerId;
    String peerName = "PC";
    byte[] transcript;
    private SecretKeySpec kIn, kOut;
    private long cIn, cOut;

    Chan(InputStream i, OutputStream o, Closeable c) {
        in = new DataInputStream(i);
        out = new DataOutputStream(o);
        conn = c;
    }

    private byte[] readFrame() throws IOException {
        int n = in.readInt();
        if (n < 0 || n > MAX_FRAME) throw new IOException("bad frame size");
        byte[] b = new byte[n];
        in.readFully(b);
        return b;
    }

    private synchronized void writeFrame(byte[] b) throws IOException {
        out.writeInt(b.length);
        out.write(b);
        out.flush();
    }

    void handshake(Crypto.Identity id, String myName) throws Exception {
        JSONObject h = new JSONObject(new String(readFrame(), StandardCharsets.UTF_8));
        if (!"hi".equals(h.optString("t")) || h.optInt("v") != 1) throw new IOException("bad hello");
        peerId = Crypto.unb64(h.getString("id"));
        byte[] peerE = Crypto.unb64(h.getString("e"));
        peerName = h.optString("name", "PC");
        PublicKey peerIdKey = Crypto.pub(peerId);
        PublicKey peerEKey = Crypto.pub(peerE);

        KeyPair eph = Crypto.genEc();
        byte[] myE = Crypto.raw(eph.getPublic());
        transcript = Crypto.sha256(Crypto.utf8("PhoneSync/1"), peerE, myE, peerId, id.pubRaw);

        JSONObject r = new JSONObject();
        r.put("t", "hi").put("v", 1).put("name", myName)
                .put("id", Crypto.b64(id.pubRaw)).put("e", Crypto.b64(myE))
                .put("sig", Crypto.b64(Crypto.sign(id.priv, cat(Crypto.utf8("P"), transcript))));
        writeFrame(r.toString().getBytes(StandardCharsets.UTF_8));

        JSONObject a = new JSONObject(new String(readFrame(), StandardCharsets.UTF_8));
        if (!"auth".equals(a.optString("t"))) throw new IOException("bad auth");
        if (!Crypto.verify(peerIdKey, cat(Crypto.utf8("C"), transcript), Crypto.unb64(a.getString("sig"))))
            throw new IOException("signature check failed");

        byte[] z = Crypto.sha256(Crypto.ecdh(eph.getPrivate(), peerEKey));
        kIn = new SecretKeySpec(Crypto.hmac(z, transcript, Crypto.utf8("c2p")), "AES");
        kOut = new SecretKeySpec(Crypto.hmac(z, transcript, Crypto.utf8("p2c")), "AES");
    }

    void send(JSONObject m) throws IOException {
        byte[] plain = m.toString().getBytes(StandardCharsets.UTF_8);
        synchronized (this) {
            try {
                Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
                c.init(Cipher.ENCRYPT_MODE, kOut, new GCMParameterSpec(128, nonce(cOut++)));
                writeFrame(c.doFinal(plain));
            } catch (IOException e) {
                throw e;
            } catch (Exception e) {
                throw new IOException(e);
            }
        }
    }

    JSONObject recv() throws IOException {
        byte[] f = readFrame();
        try {
            Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
            c.init(Cipher.DECRYPT_MODE, kIn, new GCMParameterSpec(128, nonce(cIn++)));
            return new JSONObject(new String(c.doFinal(f), StandardCharsets.UTF_8));
        } catch (Exception e) {
            throw new IOException("decrypt failed", e);
        }
    }

    void close() {
        try {
            conn.close();
        } catch (Exception ignored) {
        }
    }

    private static byte[] nonce(long ctr) {
        byte[] n = new byte[12];
        for (int i = 0; i < 8; i++) n[11 - i] = (byte) (ctr >>> (8 * i));
        return n;
    }

    static byte[] cat(byte[]... parts) {
        int n = 0;
        for (byte[] p : parts) n += p.length;
        byte[] r = new byte[n];
        int o = 0;
        for (byte[] p : parts) {
            System.arraycopy(p, 0, r, o, p.length);
            o += p.length;
        }
        return r;
    }
}
