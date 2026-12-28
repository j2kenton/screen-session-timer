package com.j2kenton.screensessiontimer;

import android.content.ComponentName;
import android.content.Context;
import android.provider.Settings;
import android.service.notification.NotificationListenerService;

/**
 * Exists only so a parent can grant notification access, which Android
 * requires before the timer may read active media sessions (the playing
 * video's title) for bonus-language detection. It deliberately never reads
 * a notification: both callbacks are empty.
 */
public final class MediaNotificationListener extends NotificationListenerService {
    private static boolean connected;

    static boolean isConnected() { return connected; }

    static ComponentName component(Context context) {
        return new ComponentName(context, MediaNotificationListener.class);
    }

    /** Whether the parent has granted notification access to this listener. */
    static boolean hasAccess(Context context) {
        String enabled = Settings.Secure.getString(context.getContentResolver(),
                "enabled_notification_listeners");
        if (enabled == null) return false;
        String flattened = component(context).flattenToString();
        String shortFlattened = component(context).flattenToShortString();
        for (String entry : enabled.split(":")) {
            if (entry.equals(flattened) || entry.equals(shortFlattened)) return true;
        }
        return false;
    }

    @Override public void onListenerConnected() { connected = true; }

    @Override public void onListenerDisconnected() { connected = false; }
}
