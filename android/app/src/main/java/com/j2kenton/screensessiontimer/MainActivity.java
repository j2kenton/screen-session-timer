package com.j2kenton.screensessiontimer;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.NotificationManager;
import android.content.Intent;
import android.content.pm.ApplicationInfo;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.HashSet;
import java.util.List;
import java.util.Set;

public final class MainActivity extends Activity {
    private static final int INK = Color.rgb(24, 48, 47);
    private static final int MUTED = Color.rgb(65, 90, 87);
    private static final int TEAL = Color.rgb(23, 88, 85);
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable updateScreen = new Runnable() {
        @Override public void run() {
            render();
            handler.postDelayed(this, 500);
        }
    };

    private TextView countdown;
    private TextView status;
    private Button usageAccess;
    private Button setup;
    private Button restrictedSettings;
    private Button notifications;
    private Button test;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setOnApplyWindowInsetsListener((view, insets) -> {
            view.setPadding(insets.getSystemWindowInsetLeft(), insets.getSystemWindowInsetTop(),
                    insets.getSystemWindowInsetRight(), insets.getSystemWindowInsetBottom());
            return insets;
        });

        LinearLayout page = new LinearLayout(this);
        page.setOrientation(LinearLayout.VERTICAL);
        page.setPadding(dp(24), dp(32), dp(24), dp(24));
        scroll.addView(page);
        setContentView(scroll);

        addText(page, getString(R.string.app_name), 30, INK, true);
        addText(page, getString(R.string.preview_description), 16, MUTED, false);

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(dp(20), dp(15), dp(20), dp(20));
        GradientDrawable background = new GradientDrawable();
        background.setColor(Color.rgb(221, 239, 235));
        background.setCornerRadius(dp(16));
        card.setBackground(background);
        add(page, card, 24);
        countdown = addText(card, TimerSession.format(TimerSession.LIMIT_MS), 54, TEAL, true);
        status = addText(card, "", 16, INK, false);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);

        usageAccess = button(page, "Allow usage access", 20,
                view -> startActivity(new Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS)));
        setup = button(page, "Enable screen lock", 8,
                view -> startActivity(new Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)));
        restrictedSettings = button(page, "App info for restricted settings", 8, view -> startActivity(
                new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", getPackageName(), null))));
        notifications = button(page, "Allow timer notifications", 8, view -> startActivity(
                new Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                        .putExtra(Settings.EXTRA_APP_PACKAGE, getPackageName())));
        test = button(page, "Start one-minute test", 20, view -> {
            TimerService service = TimerService.connected();
            if (service == null) return;
            if (service.isArmed()) service.stop();
            else service.arm();
            render();
        });
        button(page, "Choose additional apps", 8, view -> chooseApps());
    }

    @Override protected void onResume() {
        super.onResume();
        updateScreen.run();
    }

    @Override protected void onPause() {
        handler.removeCallbacks(updateScreen);
        super.onPause();
    }

    private void render() {
        TimerService service = TimerService.connected();
        boolean connected = service != null;
        boolean hasUsageAccess = ForegroundApp.hasAccess(this);
        boolean canNotify = getSystemService(NotificationManager.class).areNotificationsEnabled();
        boolean armed = connected && service.isArmed();
        usageAccess.setVisibility(hasUsageAccess ? View.GONE : View.VISIBLE);
        setup.setVisibility(connected ? View.GONE : View.VISIBLE);
        restrictedSettings.setVisibility(connected ? View.GONE : View.VISIBLE);
        notifications.setVisibility(canNotify ? View.GONE : View.VISIBLE);
        test.setEnabled(armed || (hasUsageAccess && connected && canNotify));
        setText(test, armed ? "Stop test" : "Start one-minute test");
        setText(countdown, TimerSession.format(connected ? service.remaining() : TimerSession.LIMIT_MS));
        String message;
        if (!hasUsageAccess) message = "Allow usage access so the timer can detect which app is open.";
        else if (!connected) message = "Enable Screen Session Timer in Accessibility settings to allow screen lock.";
        else if (!canNotify && !armed) message = "Allow notifications to get the cutoff warning.";
        else message = service.status();
        setText(status, message);
    }

    private void chooseApps() {
        TrackedApps tracked = new TrackedApps(this);
        List<ApplicationInfo> available = tracked.selectableApps();
        Set<String> selected = new HashSet<>(tracked.extras());
        String[] labels = new String[available.size()];
        boolean[] checked = new boolean[available.size()];
        for (int i = 0; i < available.size(); i++) {
            ApplicationInfo app = available.get(i);
            labels[i] = tracked.label(app);
            checked[i] = selected.contains(app.packageName);
        }
        new AlertDialog.Builder(this)
                .setTitle("Choose additional apps")
                .setMultiChoiceItems(labels, checked, (dialog, which, isChecked) -> {
                    String app = available.get(which).packageName;
                    if (isChecked) selected.add(app);
                    else selected.remove(app);
                })
                .setPositiveButton("Save", (dialog, which) -> tracked.saveExtras(selected))
                .setNegativeButton("Cancel", null)
                .show();
    }

    private TextView addText(LinearLayout parent, String text, int size, int color, boolean bold) {
        TextView view = new TextView(this);
        view.setText(text);
        view.setTextSize(size);
        view.setTextColor(color);
        if (bold) view.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        add(parent, view, 4);
        return view;
    }

    private Button button(LinearLayout parent, String title, int margin, View.OnClickListener click) {
        Button button = new Button(this);
        button.setText(title);
        button.setAllCaps(false);
        button.setMinHeight(dp(48));
        button.setOnClickListener(click);
        add(parent, button, margin);
        return button;
    }

    private void add(LinearLayout parent, View view, int margin) {
        LinearLayout.LayoutParams layout = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        layout.topMargin = dp(margin);
        parent.addView(view, layout);
    }

    private static void setText(TextView view, String value) {
        if (!value.contentEquals(view.getText())) view.setText(value);
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }
}
