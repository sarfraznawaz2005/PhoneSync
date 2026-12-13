package com.phonesync.app;

import android.service.notification.NotificationListenerService;
import android.service.notification.StatusBarNotification;

/** Receives every phone notification (after the user allows Notification access). */
public class Listener extends NotificationListenerService {
    @Override
    public void onListenerConnected() {
        Hub.app = getApplicationContext();
        Hub.listener = this;
        try {
            SyncService.start(this);
        } catch (Exception ignored) {
        }
        Hub.io.execute(() -> {
            Hub.broadcast(Hub.info());
            Hub.broadcast(Hub.fullList());
        });
    }

    @Override
    public void onListenerDisconnected() {
        if (Hub.listener == this) Hub.listener = null;
        Hub.io.execute(() -> Hub.broadcast(Hub.info()));
    }

    @Override
    public void onNotificationPosted(StatusBarNotification sbn) {
        Hub.io.execute(() -> Hub.onPosted(sbn));
    }

    @Override
    public void onNotificationRemoved(StatusBarNotification sbn) {
        Hub.io.execute(() -> Hub.onRemoved(sbn));
    }
}
