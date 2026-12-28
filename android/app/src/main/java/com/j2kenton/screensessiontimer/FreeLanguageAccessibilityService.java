package com.j2kenton.screensessiontimer;

import android.accessibilityservice.AccessibilityService;
import android.os.SystemClock;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;
import android.view.accessibility.AccessibilityWindowInfo;

import java.util.ArrayDeque;
import java.util.Deque;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

/**
 * The opt-in bonus-language reader, separate from the timer's own
 * accessibility service (which never reads window content). A parent turns
 * this on only if they enable bonus languages. Even then it reads visible
 * text only inside the apps the parent chose for bonus languages, skips
 * password fields, and keeps nothing but the language verdict: the text is
 * examined in memory and discarded, never stored, logged or sent anywhere.
 */
public final class FreeLanguageAccessibilityService extends AccessibilityService {
    private static FreeLanguageAccessibilityService connected;
    private static final int MAX_NODES = 600;
    private static final int MAX_TEXT_CHARS = 4_000;
    private static final long MIN_SCAN_GAP_MS = 1_000;

    private TimerPreferences preferences;
    private final Map<String, Long> lastScanAt = new HashMap<>();

    static FreeLanguageAccessibilityService connected() { return connected; }

    @Override protected void onServiceConnected() {
        preferences = new TimerPreferences(this);
        connected = this;
        scanNow();
    }

    @Override public void onAccessibilityEvent(AccessibilityEvent event) {
        if (connected != this || preferences == null || !preferences.freeLanguagesEnabled()) return;
        CharSequence packageName = event.getPackageName();
        if (packageName == null) return;
        String app = packageName.toString();
        if (!preferences.freeLanguageApps().contains(app)) return;
        scan(app);
    }

    @Override public void onInterrupt() { }

    @Override public boolean onUnbind(android.content.Intent intent) {
        disconnect();
        return super.onUnbind(intent);
    }

    @Override public void onDestroy() {
        disconnect();
        super.onDestroy();
    }

    private void disconnect() {
        if (connected != this) return;
        connected = null;
        // Permission/service loss means counted, never free: drop every
        // text verdict this service was sustaining.
        FreeLanguageSignals.clear();
        TimerService service = TimerService.connected();
        if (service != null) service.freeLanguageSignalChanged();
    }

    /** Periodic re-check, driven by TimerService's poll while it runs. */
    void scanNow() {
        if (connected != this || preferences == null || !preferences.freeLanguagesEnabled()) return;
        Set<String> apps = preferences.freeLanguageApps();
        List<AccessibilityWindowInfo> windows = getWindows();
        if (windows != null) {
            for (AccessibilityWindowInfo window : windows) {
                if (window.getType() != AccessibilityWindowInfo.TYPE_APPLICATION) continue;
                AccessibilityNodeInfo root = window.getRoot();
                if (root == null || root.getPackageName() == null) continue;
                String app = root.getPackageName().toString();
                if (apps.contains(app)) scan(app, root);
            }
        }
    }

    private void scan(String app) {
        AccessibilityNodeInfo root = getRootInActiveWindow();
        if (root == null || root.getPackageName() == null
                || !app.equals(root.getPackageName().toString())) return;
        scan(app, root);
    }

    private void scan(String app, AccessibilityNodeInfo root) {
        long now = SystemClock.elapsedRealtime();
        Long previous = lastScanAt.get(app);
        if (previous != null && now - previous < MIN_SCAN_GAP_MS) return;
        lastScanAt.put(app, now);
        StringBuilder captions = new StringBuilder();
        StringBuilder onScreen = new StringBuilder();
        Deque<AccessibilityNodeInfo> queue = new ArrayDeque<>();
        queue.add(root);
        int visited = 0;
        while (!queue.isEmpty() && visited < MAX_NODES) {
            AccessibilityNodeInfo node = queue.removeFirst();
            visited++;
            if (node.isPassword() || !node.isVisibleToUser()) continue;
            String viewId = node.getViewIdResourceName();
            boolean captionNode = viewId != null && (viewId.contains("caption")
                    || viewId.contains("subtitle"));
            CharSequence text = node.getText();
            // Captions are plain text. A description or a tappable view is the
            // captions button, labelled in the app's language, not the video's.
            if (captionNode && (text == null || text.length() == 0 || node.isClickable())) {
                captionNode = false;
                text = null;
            } else if (text == null || text.length() == 0) text = node.getContentDescription();
            if (text != null && text.length() > 0) {
                if (captionNode) append(captions, text);
                // Title-like or long visible text only: short labels are
                // usually the app's own interface, whose language says
                // nothing about the video.
                else if ((viewId != null && viewId.contains("title")) || text.length() >= 24)
                    append(onScreen, text);
            }
            for (int i = 0; i < node.getChildCount(); i++) {
                AccessibilityNodeInfo child = node.getChild(i);
                if (child != null) queue.addLast(child);
            }
        }
        // Text is discarded here; only the verdict crosses into the timer.
        String captionLanguage = FreeLanguage.captionUpdate(captions.toString(),
                FreeLanguageSignals.language(app, FreeLanguage.Source.CAPTIONS));
        if (captionLanguage != null)
            FreeLanguageSignals.report(new FreeLanguage.Signal(app, captionLanguage,
                    FreeLanguage.Source.CAPTIONS, now));
        FreeLanguageSignals.report(new FreeLanguage.Signal(app,
                FreeLanguage.languageFromText(onScreen.toString(), 6),
                FreeLanguage.Source.ON_SCREEN_TEXT, now));
    }

    private static void append(StringBuilder into, CharSequence text) {
        if (into.length() >= MAX_TEXT_CHARS) return;
        into.append(text, 0, Math.min(text.length(), MAX_TEXT_CHARS - into.length()));
        into.append('\n');
    }
}
