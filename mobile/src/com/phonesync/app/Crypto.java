package com.phonesync.app;

import android.content.Context;
import android.util.Base64;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.math.BigInteger;
import java.security.KeyFactory;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.MessageDigest;
import java.security.PrivateKey;
import java.security.PublicKey;
import java.security.SecureRandom;
import java.security.Signature;
import java.security.interfaces.ECPublicKey;
import java.security.spec.ECGenParameterSpec;
import java.security.spec.ECParameterSpec;
import java.security.spec.ECPoint;
import java.security.spec.ECPublicKeySpec;
import java.security.spec.PKCS8EncodedKeySpec;
import java.security.spec.X509EncodedKeySpec;

import javax.crypto.KeyAgreement;
import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

/** Small crypto helpers. P-256 ECDSA/ECDH, SHA-256, HMAC-SHA256. Public keys travel as 65-byte 04|X|Y. */
final class Crypto {
    static final SecureRandom RNG = new SecureRandom();
    private static ECParameterSpec params;

    static KeyPair genEc() throws Exception {
        KeyPairGenerator g = KeyPairGenerator.getInstance("EC");
        g.initialize(new ECGenParameterSpec("secp256r1"), RNG);
        KeyPair kp = g.generateKeyPair();
        if (params == null) params = ((ECPublicKey) kp.getPublic()).getParams();
        return kp;
    }

    static byte[] raw(PublicKey pk) {
        ECPoint w = ((ECPublicKey) pk).getW();
        byte[] out = new byte[65];
        out[0] = 4;
        fix32(w.getAffineX(), out, 1);
        fix32(w.getAffineY(), out, 33);
        return out;
    }

    private static void fix32(BigInteger v, byte[] dst, int off) {
        byte[] b = v.toByteArray();
        int n = Math.min(b.length, 32);
        System.arraycopy(b, b.length - n, dst, off + 32 - n, n);
    }

    static PublicKey pub(byte[] raw) throws Exception {
        if (raw == null || raw.length != 65 || raw[0] != 4) throw new IllegalArgumentException("bad public key");
        if (params == null) genEc();
        byte[] x = new byte[32], y = new byte[32];
        System.arraycopy(raw, 1, x, 0, 32);
        System.arraycopy(raw, 33, y, 0, 32);
        ECPoint p = new ECPoint(new BigInteger(1, x), new BigInteger(1, y));
        return KeyFactory.getInstance("EC").generatePublic(new ECPublicKeySpec(p, params));
    }

    static byte[] sign(PrivateKey k, byte[] data) throws Exception {
        Signature s = Signature.getInstance("SHA256withECDSA");
        s.initSign(k);
        s.update(data);
        return s.sign();
    }

    static boolean verify(PublicKey k, byte[] data, byte[] sig) {
        try {
            Signature s = Signature.getInstance("SHA256withECDSA");
            s.initVerify(k);
            s.update(data);
            return s.verify(sig);
        } catch (Exception e) {
            return false;
        }
    }

    static byte[] ecdh(PrivateKey mine, PublicKey theirs) throws Exception {
        KeyAgreement ka = KeyAgreement.getInstance("ECDH");
        ka.init(mine);
        ka.doPhase(theirs, true);
        return ka.generateSecret();
    }

    static byte[] sha256(byte[]... parts) {
        try {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            for (byte[] p : parts) md.update(p);
            return md.digest();
        } catch (Exception e) {
            throw new RuntimeException(e);
        }
    }

    static byte[] hmac(byte[] key, byte[]... parts) {
        try {
            Mac m = Mac.getInstance("HmacSHA256");
            m.init(new SecretKeySpec(key, "HmacSHA256"));
            for (byte[] p : parts) m.update(p);
            return m.doFinal();
        } catch (Exception e) {
            throw new RuntimeException(e);
        }
    }

    static byte[] random(int n) {
        byte[] b = new byte[n];
        RNG.nextBytes(b);
        return b;
    }

    static byte[] utf8(String s) {
        return s.getBytes(java.nio.charset.StandardCharsets.UTF_8);
    }

    static String b64(byte[] b) {
        return Base64.encodeToString(b, Base64.NO_WRAP);
    }

    static byte[] unb64(String s) {
        return Base64.decode(s, Base64.NO_WRAP);
    }

    /** 6-digit short authentication string, same formula on the PC. */
    static String sas(byte[] npc, byte[] nphone, byte[] transcript) {
        byte[] h = sha256(utf8("PhoneSync-SAS"), npc, nphone, transcript);
        long v = ((h[0] & 0xffL) << 24) | ((h[1] & 0xffL) << 16) | ((h[2] & 0xffL) << 8) | (h[3] & 0xffL);
        return String.format(java.util.Locale.US, "%06d", v % 1000000L);
    }

    /** Short fingerprint for showing to the user. */
    static String fingerprint(byte[] pubRaw) {
        byte[] h = sha256(pubRaw);
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < 4; i++) {
            if (i > 0) sb.append(':');
            sb.append(String.format("%02X", h[i]));
        }
        return sb.toString();
    }

    /** Long-term identity key of this phone, kept in app-private storage. */
    static final class Identity {
        final PrivateKey priv;
        final byte[] pubRaw;

        private Identity(PrivateKey p, byte[] r) {
            priv = p;
            pubRaw = r;
        }

        private static Identity cached;

        static synchronized Identity get(Context ctx) throws Exception {
            if (cached != null) return cached;
            File fk = new File(ctx.getFilesDir(), "id.key");
            File fp = new File(ctx.getFilesDir(), "id.pub");
            KeyFactory kf = KeyFactory.getInstance("EC");
            if (fk.exists() && fp.exists()) {
                PrivateKey pk = kf.generatePrivate(new PKCS8EncodedKeySpec(read(fk)));
                PublicKey pub = kf.generatePublic(new X509EncodedKeySpec(read(fp)));
                if (params == null) params = ((ECPublicKey) pub).getParams();
                cached = new Identity(pk, raw(pub));
            } else {
                KeyPair kp = genEc();
                write(fk, kp.getPrivate().getEncoded());
                write(fp, kp.getPublic().getEncoded());
                cached = new Identity(kp.getPrivate(), raw(kp.getPublic()));
            }
            return cached;
        }

        private static byte[] read(File f) throws Exception {
            try (FileInputStream in = new FileInputStream(f)) {
                ByteArrayOutputStream bo = new ByteArrayOutputStream();
                byte[] buf = new byte[1024];
                int n;
                while ((n = in.read(buf)) > 0) bo.write(buf, 0, n);
                return bo.toByteArray();
            }
        }

        private static void write(File f, byte[] b) throws Exception {
            try (FileOutputStream o = new FileOutputStream(f)) {
                o.write(b);
            }
        }
    }
}
