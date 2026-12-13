package com.phonesync.app;

import android.app.Activity;
import android.content.Intent;
import android.os.Bundle;
import android.widget.Toast;

import org.json.JSONObject;

/** "Share › PhoneSync": sends the shared text to the paired PC's clipboard. Has no screen. */
public class ShareActivity extends Activity {
    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        Intent i = getIntent();
        CharSequence text = i == null ? null : i.getCharSequenceExtra(Intent.EXTRA_TEXT);
        Toast.makeText(this, sendToPc(text), Toast.LENGTH_SHORT).show();
        finish();
    }

    /** Sends text to every connected, paired PC. Returns a short message for the user. */
    static String sendToPc(CharSequence text) {
        if (text == null || text.length() == 0) return "Nothing to send.";
        boolean any = false;
        for (Session s : Hub.sessions) if (s.paired) any = true;
        if (!any) return "No PC is connected.";
        String t = text.toString();
        if (t.length() > 100_000) t = t.substring(0, 100_000);
        try {
            Hub.broadcast(new JSONObject().put("t", "clip").put("text", t));
        } catch (Exception e) {
            return "Could not send.";
        }
        return "Sent to PC clipboard.";
    }
}
