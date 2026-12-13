package com.phonesync.app;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.provider.Telephony;
import android.telephony.SmsMessage;

/**
 * Optional fallback. Android 15+ can hide SMS text (and OTPs) from notification apps.
 * When the user turns on "Read SMS directly", every incoming SMS is also sent to the PC with its full text.
 */
public class SmsReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context c, Intent i) {
        if (!Telephony.Sms.Intents.SMS_RECEIVED_ACTION.equals(i.getAction())) return;
        if (!Store.smsOtp(c)) return;
        Hub.app = c.getApplicationContext();
        SmsMessage[] msgs = Telephony.Sms.Intents.getMessagesFromIntent(i);
        if (msgs == null || msgs.length == 0) return;
        StringBuilder body = new StringBuilder();
        String from = msgs[0].getDisplayOriginatingAddress();
        for (SmsMessage m : msgs) body.append(m.getDisplayMessageBody());
        String text = body.toString();
        Hub.onSms(from == null ? "SMS" : from, text, System.currentTimeMillis());
    }
}
