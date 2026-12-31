package com.j2kenton.screensessiontimer;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.KeyguardManager;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.TimePickerDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Intent;
import android.content.res.Configuration;
import android.content.pm.ApplicationInfo;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.util.TypedValue;
import android.text.InputType;
import android.text.format.DateFormat;
import android.text.format.DateUtils;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.ArrayAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.RadioButton;
import android.widget.RadioGroup;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.Calendar;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;

public class MainActivity extends Activity {
    public static final class OverlayControls extends MainActivity { }

    // Theme colours, resolved in onCreate so Parent controls and the main
    // screen follow the system light/dark setting (values-night theme).
    private int ink = Color.rgb(24, 48, 47);
    private int muted = Color.rgb(65, 90, 87);
    private int teal = Color.rgb(23, 88, 85);
    private int cardTint = Color.rgb(221, 239, 235);
    private int hairline = Color.rgb(206, 220, 217);
    private int warningInk = Color.rgb(140, 60, 20);
    private static final int CONFIRM_PARENT = 1;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable updateScreen = new Runnable() {
        @Override public void run() {
            render();
            handler.postDelayed(this, 500);
        }
    };

    private TextView countdown;
    private TextView status;
    private TextView healthWarning;
    private Button usageAccess;
    private Button setup;
    private Button restrictedSettings;
    private Button notifications;
    private Button parentControls;
    private TextView parentLockNotice;
    private Button finishUpdate;
    private boolean awaitingInstallSettings;
    private boolean awaitingManualUpdate;
    // True while Parent controls is open: the screen lock is confirmed once,
    // when it opens, and not again until it is closed.
    private boolean parentSession;
    // The Parent controls section showing, or null for Today; setting
    // dialogs return to it. The Today status mirrors the main countdown.
    private String parentSection;
    private TextView parentCountdown;
    private TextView parentStatus;
    private TextView freeLanguageSetup;
    private TimerPreferences preferences;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        if ((getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK)
                == Configuration.UI_MODE_NIGHT_YES) {
            ink = Color.rgb(226, 238, 235);
            muted = Color.rgb(160, 184, 179);
            teal = Color.rgb(127, 200, 188);
            cardTint = Color.rgb(27, 48, 45);
            hairline = Color.rgb(104, 130, 125);
            warningInk = Color.rgb(255, 183, 140);
        }
        preferences = new TimerPreferences(this);
        if (!(this instanceof OverlayControls)) AndroidUpdates.schedule(this, false);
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

        addText(page, getString(R.string.app_name), 30, ink, true);
        addText(page, getString(R.string.preview_description), 16, muted, false);

        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(dp(20), dp(15), dp(20), dp(20));
        GradientDrawable background = new GradientDrawable();
        background.setColor(cardTint);
        background.setCornerRadius(dp(16));
        card.setBackground(background);
        add(page, card, 24);
        countdown = addText(card, TimerSession.format(preferences.soft() * TimerSession.MINUTE_MS), 54, teal, true);
        status = addText(card, "", 16, ink, false);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        healthWarning = addText(card, "", 15, warningInk, true);
        healthWarning.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        healthWarning.setVisibility(View.GONE);

        usageAccess = button(page, "Allow usage access", 20,
                view -> startActivity(new Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS)));
        setup = button(page, "Enable screen lock", 8,
                view -> startActivity(new Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)));
        restrictedSettings = button(page, "App info for restricted settings", 8, view -> startActivity(
                new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", getPackageName(), null))));
        notifications = button(page, "Allow timer notifications", 8, view -> startActivity(
                new Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                        .putExtra(Settings.EXTRA_APP_PACKAGE, getPackageName())));
        View divider = new View(this);
        divider.setBackgroundColor(hairline);
        LinearLayout.LayoutParams line = new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(1));
        line.topMargin = dp(12);
        page.addView(divider, line);
        finishUpdate = button(page, "Approve app update", 12, view -> {
            PendingIntent approval = AndroidUpdates.pendingApproval(this);
            if (approval != null) {
                try { approval.send(); } catch (PendingIntent.CanceledException expired) { render(); }
            }
        });
        // Sounds, speech and the countdown change no limit, so they open
        // without the screen lock, unlike Parent controls below.
        Button alerts = button(page, "Alerts & countdown", 12, view -> showAlerts());
        alignWithIcon(alerts);
        alerts.setCompoundDrawablesRelativeWithIntrinsicBounds(R.drawable.ic_alerts, 0, 0, 0);
        alerts.setCompoundDrawableTintList(alerts.getTextColors());
        parentControls = button(page, "Parent controls", 8, view -> authenticateParent());
        alignWithIcon(parentControls);
        parentLockNotice = addText(page,
                "Parent controls are unavailable until a parent-only device PIN or screen lock is set.",
                15, muted, false);
        parentLockNotice.setVisibility(View.GONE);
        if (state == null && this instanceof OverlayControls) authenticateParent();
    }

    @Override protected void onResume() {
        super.onResume();
        if (awaitingInstallSettings) {
            awaitingInstallSettings = false;
            if (getPackageManager().canRequestPackageInstalls()) AndroidUpdates.schedule(this, true);
        }
        if (awaitingManualUpdate) {
            awaitingManualUpdate = false;
            if (getPackageManager().canRequestPackageInstalls()) checkForUpdatesNow();
        }
        boolean secure = getSystemService(KeyguardManager.class).isDeviceSecure();
        parentControls.setCompoundDrawablesRelativeWithIntrinsicBounds(secure ? R.drawable.ic_lock : R.drawable.ic_lock_open, 0, 0, 0);
        parentControls.setContentDescription(secure ? "Parent controls, parent-only device screen lock required"
                : "Parent controls unavailable, parent-only device screen lock not set");
        parentLockNotice.setVisibility(secure ? View.GONE : View.VISIBLE);
        updateScreen.run();
    }

    @Override protected void onPause() {
        handler.removeCallbacks(updateScreen);
        super.onPause();
    }

    private void render() {
        if (freeLanguageSetup != null) setText(freeLanguageSetup, freeLanguageSetupStatus());
        finishUpdate.setVisibility(AndroidUpdates.pendingApproval(this) == null ? View.GONE : View.VISIBLE);
        TimerService service = TimerService.connected();
        boolean connected = service != null;
        boolean hasUsageAccess = ForegroundApp.hasAccess(this);
        boolean canNotify = getSystemService(NotificationManager.class).areNotificationsEnabled();
        boolean armed = connected && service.isArmed();
        List<TimerHealth.Issue> issues = TimerHealth.evaluate(hasUsageAccess, connected, canNotify, false,
                preferences.freeLanguagesEnabled(),
                FreeLanguageAccessibilityService.connected() != null,
                MediaNotificationListener.hasAccess(this));
        if (issues.isEmpty()) {
            healthWarning.setVisibility(View.GONE);
        } else {
            StringBuilder warning = new StringBuilder("Needs attention: ");
            for (int index = 0; index < issues.size(); index++) {
                if (index > 0) warning.append("; ");
                warning.append(healthIssueShort(issues.get(index)));
            }
            warning.append(". A parent can check Parent controls \u2192 This device \u2192 Timer health.");
            setText(healthWarning, warning.toString());
            healthWarning.setVisibility(View.VISIBLE);
        }
        usageAccess.setVisibility(hasUsageAccess ? View.GONE : View.VISIBLE);
        setup.setVisibility(connected ? View.GONE : View.VISIBLE);
        restrictedSettings.setVisibility(connected ? View.GONE : View.VISIBLE);
        notifications.setVisibility(canNotify ? View.GONE : View.VISIBLE);
        long until = preferences.disabledUntil();
        if (TimerPreferences.isDisabled(until, System.currentTimeMillis())) {
            setText(countdown, "Disabled");
            setText(status, until == TimerPreferences.UNTIL_ENABLED ? "Until you turn it back on"
                    : "Until " + DateUtils.formatDateTime(this, until, DateUtils.FORMAT_SHOW_DATE | DateUtils.FORMAT_SHOW_TIME));
            mirrorParentStatus();
            return;
        }
        boolean watchLimit = preferences.watchLimit();
        long remaining = connected ? service.remaining() : preferences.soft() * TimerSession.MINUTE_MS;
        boolean overdue = armed && remaining == 0;
        setText(countdown, watchLimit ? TimerSession.format(overdue ? service.timeToLock() : remaining) : "Watch limit off");
        String message;
        if (!hasUsageAccess) message = "Allow usage access so the timer can detect which app is open.";
        else if (!connected) message = "Enable Screen Session Timer in Accessibility settings to allow screen lock.";
        else if (!watchLimit) message = preferences.dailyEnabled() ? "Daily limit is on."
                : preferences.bedtime().enabled ? "Bedtime schedule is on." : "Bedtime schedule is off.";
        else if (overdue && !service.sessionExpired() && !service.bonusLanguagePlaying()) message = "Buffer time. Countdown to screen lock.";
        else message = service.status();
        String languages = connected ? service.languageLines() : "";
        setText(status, languages.isEmpty() ? message : message + "\n" + languages);
        mirrorParentStatus();
    }

    // Parent controls' Today section shows the same countdown and status.
    private void mirrorParentStatus() {
        if (parentCountdown != null) setText(parentCountdown, countdown.getText().toString());
        if (parentStatus != null) setText(parentStatus, status.getText().toString());
    }

    private void startSession(boolean test) {
        TimerService service = TimerService.connected();
        if (service == null || !ForegroundApp.hasAccess(this)) {
            new AlertDialog.Builder(this).setMessage("Finish enabling app detection and screen lock first.")
                    .setPositiveButton("OK", null).show();
            return;
        }
        service.arm(test);
        render();
    }

    /**
     * The whole parent menu is gated on the device credential, and fails closed:
     * with no secure screen lock, or if Android cannot offer a credential prompt,
     * parent controls stay unavailable. The device PIN/pattern/password therefore
     * has to be one only a parent knows; a lock the child knows protects nothing.
     * There is deliberately no separate in-app parent PIN.
     */
    private void authenticateParent() {
        if (!getSystemService(KeyguardManager.class).isDeviceSecure()) {
            requireScreenLock();
            return;
        }
        Intent unlock = getSystemService(KeyguardManager.class)
                .createConfirmDeviceCredentialIntent("Parent controls", "Unlock to manage Screen Session Timer.");
        if (unlock == null) {
            new AlertDialog.Builder(this).setTitle("Parent controls unavailable")
                    .setMessage("Android could not ask for the device screen lock, so parent controls stay locked. "
                            + "Check that a parent-only device PIN or screen lock is set, then try again.")
                    .setPositiveButton("OK", (dialog, which) -> {
                        if (this instanceof OverlayControls) finish();
                    })
                    .setOnCancelListener(dialog -> {
                        if (this instanceof OverlayControls) finish();
                    })
                    .show();
            return;
        }
        startActivityForResult(unlock, CONFIRM_PARENT);
    }

    @Override protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != CONFIRM_PARENT) return;
        if (resultCode == RESULT_OK) {
            UsageLog.append(this, "Parent controls unlocked");
            parentSession = true; parentSection = null; showParentControls();
        } else {
            UsageLog.append(this, "Parent controls unlock not completed");
            if (this instanceof OverlayControls) finish();
        }
    }

    /**
     * Parent controls opens on Today: the status, everyday actions, and the
     * other sections (Limits, Family, This device),
     * in the same order as the Windows control panel. Every setting dialog
     * returns to the section it was opened from. Back or Close on Today
     * closes Parent controls; Back in a section returns to Today.
     */
    private void showParentControls() {
        // Defence in depth: never show the panel if the lock was removed meanwhile.
        if (!getSystemService(KeyguardManager.class).isDeviceSecure()) {
            requireScreenLock();
            return;
        }
        if (isFinishing() || isDestroyed()) return;
        if (parentSection == null) showParentToday();
        else showParentSection(parentSection);
    }

    private void showParentToday() {
        parentSection = null;
        TimerService service = TimerService.connected();
        boolean armed = service != null && service.isArmed();
        boolean disabled = TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis());
        LinearLayout form = parentForm();
        // Hero: the countdown with its status beside it, not stacked above
        // a pile of buttons. Words in place of the clock ("Watch limit off")
        // can fill the whole row, so then the status goes underneath.
        boolean clock = !disabled && preferences.watchLimit();
        LinearLayout hero = new LinearLayout(this);
        hero.setOrientation(clock ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        if (clock) hero.setGravity(Gravity.CENTER_VERTICAL);
        parentCountdown = new TextView(this);
        parentCountdown.setText(countdown.getText().toString());
        parentCountdown.setTextSize(40);
        parentCountdown.setTextColor(teal);
        parentCountdown.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        hero.addView(parentCountdown, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT));
        parentStatus = new TextView(this);
        parentStatus.setText(status.getText().toString());
        parentStatus.setTextSize(15);
        parentStatus.setTextColor(muted);
        parentStatus.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        LinearLayout.LayoutParams statusLayout = new LinearLayout.LayoutParams(
                clock ? 0 : LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT, clock ? 1 : 0);
        if (clock) statusLayout.leftMargin = dp(14);
        hero.addView(parentStatus, statusLayout);
        add(form, hero, 4);
        AlertDialog[] shown = new AlertDialog[1];
        sectionHeading(form, "Quick actions");
        java.util.List<String[]> quickLabels = new ArrayList<>();
        java.util.List<Runnable> quickActions = new ArrayList<>();
        if (!disabled && armed && preferences.watchLimit()) {
            quickLabels.add(new String[] {"Set time remaining", ""});
            quickActions.add(() -> editRemaining(service));
        }
        if (!disabled && preferences.watchLimit()) {
            quickLabels.add(new String[] {"Start new turn", ""});
            quickActions.add(() -> { startSession(false); showParentControls(); });
        }
        if (!disabled && armed && preferences.watchLimit()) {
            quickLabels.add(new String[] {"End turn", ""});
            quickActions.add(() -> {
                TimerService connected = TimerService.connected();
                if (connected != null) connected.stop();
                render();
                showParentControls();
            });
        }
        if (disabled) {
            quickLabels.add(new String[] {"Enable timer now", ""});
            quickActions.add(() -> {
                if (requireScreenLock()) { setTrackingDisabledUntil(0); showParentControls(); }
            });
        } else {
            quickLabels.add(new String[] {"Disable timer", ""});
            quickActions.add(() -> { if (requireScreenLock()) editTrackingDisable(); });
        }
        if (FamilyNetwork.Link.load(this) != null) {
            quickLabels.add(new String[] {"Set time or stop another device", "accent"});
            quickActions.add(() -> { if (requireScreenLock()) findFamilyDevices(); });
        }
        quickLabels.add(new String[] {"View usage log", ""});
        quickActions.add(() -> { if (requireScreenLock()) showLogs(); });
        quickActionChips(form, shown, quickLabels, quickActions);

        sectionHeading(form, "Settings");
        sectionItem(form, shown, R.drawable.ic_limits, "Limits",
                ParentPanelText.limitsSummary(preferences.watchLimit(), preferences.soft(),
                        preferences.sessionBuffer(), preferences.dailyEnabled(),
                        preferences.bedtime().enabled));
        sectionItem(form, shown, R.drawable.ic_family, "Family",
                ParentPanelText.familySummary(FamilyNetwork.Link.load(this) != null));
        sectionItem(form, shown, R.drawable.ic_device, "This device",
                ParentPanelText.deviceSummary(parentHealthCount()));

        AlertDialog.Builder panel = new AlertDialog.Builder(this).setTitle("Parent controls").setView(scrolled(form))
                .setOnCancelListener(dialog -> closeParentControls());
        if (this instanceof OverlayControls)
            panel.setNegativeButton("Back to game or video", (dialog, which) -> closeParentControls());
        else panel.setNegativeButton("Close", (dialog, which) -> closeParentControls());
        shown[0] = panel.show();
        shown[0].setOnDismissListener(dismissed -> {
            parentCountdown = null;
            parentStatus = null;
        });
    }

    private void showParentSection(String section) {
        parentSection = section;
        LinearLayout form = parentForm();
        AlertDialog[] shown = new AlertDialog[1];
        switch (section) {
            case "Limits":
                parentItem(form, shown, "Session limit", this::editDefaults);
                parentItem(form, shown, "Daily limit", this::editDailyLimit);
                parentItem(form, shown, "Bedtime schedule", this::editBedtime);
                addNote(form, "A break of " + (TimerSession.BREAK_MS / TimerSession.MINUTE_MS)
                        + " minutes away from tracked apps starts a fresh turn.");
                sectionHeading(form, "What counts");
                parentItem(form, shown, "Tracked apps", this::chooseApps);
                parentItem(form, shown, "Bonus languages", this::showFreeLanguages);
                break;
            case "Family": {
                FamilyNetwork.Link link = FamilyNetwork.Link.load(this);
                addNote(form, link != null ? "Linked as " + link.displayName() + "." : "Not linked to a family network.");
                if (link != null) parentItem(form, shown, "Set time or stop another device",
                        () -> { if (requireScreenLock()) findFamilyDevices(); });
                parentItem(form, shown, "Family network", () -> { if (requireScreenLock()) editFamily(); });
                break;
            }
            case "This device": {
                int health = parentHealthCount();
                parentItem(form, shown, health == 0 ? "Timer health" : "Timer health (" + health + " to check)",
                        () -> { if (requireScreenLock()) showTimerHealth(); });
                boolean disabled = TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis());
                if (!disabled && preferences.watchLimit())
                    parentItem(form, shown, "Run one-minute test", () -> { startSession(true); showParentControls(); });
                parentItem(form, shown, "Automatic updates", () -> { if (requireScreenLock()) editAutomaticUpdates(); });
                parentItem(form, shown, "Check for updates now", () -> { if (requireScreenLock()) checkForUpdatesNow(); });
                break;
            }
            default:
                break;
        }
        shown[0] = new AlertDialog.Builder(this).setTitle(section).setView(scrolled(form))
                .setNegativeButton("Back", (dialog, which) -> showParentToday())
                .setOnCancelListener(dialog -> showParentToday())
                .show();
    }

    private void closeParentControls() {
        parentSession = false;
        parentSection = null;
        parentCountdown = null;
        parentStatus = null;
        if (this instanceof OverlayControls) finish();
    }

    // After a family dialog that ends the flow, back to Parent controls.
    private void returnToParentControls() {
        if (parentSession && !isFinishing() && !isDestroyed()) showParentControls();
    }

    private LinearLayout parentForm() {
        LinearLayout form = settingsForm();
        form.setPadding(dp(24), dp(8), dp(24), dp(8));
        return form;
    }

    private ScrollView scrolled(LinearLayout form) {
        ScrollView scroll = new ScrollView(this);
        scroll.addView(form);
        return scroll;
    }

    // A small-caps section label; white space and type size do the
    // grouping, so categories read as categories, not buttons.
    private void sectionHeading(LinearLayout form, String text) {
        TextView heading = addText(form, text, 12, muted, true);
        heading.setAllCaps(true);
        heading.setLetterSpacing(0.12f);
        heading.setAccessibilityHeading(true);
        heading.setPadding(0, dp(20), 0, dp(2));
    }

    private View hairline() {
        View line = new View(this);
        line.setBackgroundColor(hairline);
        line.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        return line;
    }

    private android.graphics.drawable.Drawable rowBackground() {
        TypedValue ripple = new TypedValue();
        getTheme().resolveAttribute(android.R.attr.selectableItemBackground, ripple, true);
        return getDrawable(ripple.resourceId);
    }

    private void addNote(LinearLayout form, String text) {
        addText(form, text, 15, muted, false);
    }

    // Everyday actions as compact outlined chips, two to a row when they
    // are short; a long label gets its own row rather than truncating.
    private void quickActionChips(LinearLayout form, AlertDialog[] shown,
            java.util.List<String[]> labels, java.util.List<Runnable> actions) {
        LinearLayout row = null;
        for (int index = 0; index < labels.size(); index++) {
            String label = labels.get(index)[0];
            boolean accent = "accent".equals(labels.get(index)[1]);
            Runnable action = actions.get(index);
            Button chip = new Button(this);
            chip.setText(label);
            chip.setAllCaps(false);
            chip.setTextSize(14);
            chip.setTextColor(accent ? teal : ink);
            chip.setMinHeight(dp(48));
            chip.setPadding(dp(14), 0, dp(14), 0);
            GradientDrawable outline = new GradientDrawable();
            outline.setCornerRadius(dp(24));
            outline.setStroke(dp(1), accent ? teal : hairline);
            chip.setBackground(outline);
            chip.setContentDescription(label);
            chip.setOnClickListener(view -> {
                if (shown[0] != null) shown[0].dismiss();
                action.run();
            });
            boolean pair = label.length() <= 18;
            if (!pair || row == null || row.getChildCount() == 2) {
                row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                add(form, row, 8);
            }
            LinearLayout.LayoutParams layout = new LinearLayout.LayoutParams(
                    pair ? 0 : LinearLayout.LayoutParams.MATCH_PARENT,
                    LinearLayout.LayoutParams.WRAP_CONTENT, pair ? 1 : 0);
            if (row.getChildCount() == 1) layout.leftMargin = dp(8);
            row.addView(chip, layout);
            if (!pair) row = null;
        }
    }

    // A control inside Parent controls: a plain list row with a chevron,
    // not a grey button slab. Its dialog closes first, and the setting
    // dialog it opens returns to that section when dismissed.
    private void parentItem(LinearLayout form, AlertDialog[] shown, String label, Runnable action) {
        LinearLayout row = panelRow(0, label, null, label, () -> {
            if (shown[0] != null) shown[0].dismiss();
            action.run();
        });
        form.addView(hairline(), new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, dp(1)));
        add(form, row, 0);
    }

    private void sectionItem(LinearLayout form, AlertDialog[] shown, int icon, String section, String summary) {
        LinearLayout row = panelRow(icon, section, summary, section + ". " + summary, () -> {
            if (shown[0] != null) shown[0].dismiss();
            showParentSection(section);
        });
        form.addView(hairline(), new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, dp(1)));
        add(form, row, 0);
    }

    // Icon in a tinted rounded tile, title, live summary, chevron. The
    // whole row is one touch target (at least 48dp tall) with one
    // TalkBack label.
    private LinearLayout panelRow(int icon, String title, String summary,
            String contentDescription, Runnable action) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setMinimumHeight(dp(56));
        row.setPadding(0, dp(10), 0, dp(10));
        row.setBackground(rowBackground());
        row.setClickable(true);
        row.setFocusable(true);
        row.setContentDescription(contentDescription);
        row.setOnClickListener(view -> action.run());
        if (icon != 0) {
            LinearLayout tile = new LinearLayout(this);
            tile.setGravity(Gravity.CENTER);
            GradientDrawable tileBackground = new GradientDrawable();
            tileBackground.setColor(cardTint);
            tileBackground.setCornerRadius(dp(11));
            tile.setBackground(tileBackground);
            tile.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS);
            ImageView image = new ImageView(this);
            image.setImageResource(icon);
            image.setColorFilter(teal);
            tile.addView(image, new LinearLayout.LayoutParams(dp(22), dp(22)));
            row.addView(tile, new LinearLayout.LayoutParams(dp(40), dp(40)));
        }
        LinearLayout texts = new LinearLayout(this);
        texts.setOrientation(LinearLayout.VERTICAL);
        texts.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS);
        TextView heading = new TextView(this);
        heading.setText(title);
        heading.setTextSize(16);
        heading.setTextColor(ink);
        texts.addView(heading);
        if (summary != null) {
            TextView detail = new TextView(this);
            detail.setText(summary);
            detail.setTextSize(13);
            detail.setTextColor(muted);
            texts.addView(detail);
        }
        LinearLayout.LayoutParams textsLayout = new LinearLayout.LayoutParams(
                0, LinearLayout.LayoutParams.WRAP_CONTENT, 1);
        textsLayout.leftMargin = dp(icon != 0 ? 12 : 2);
        row.addView(texts, textsLayout);
        TextView chevron = new TextView(this);
        chevron.setText("\u203a");
        chevron.setTextSize(22);
        chevron.setTextColor(muted);
        chevron.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        row.addView(chevron, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT));
        return row;
    }

    private Switch settingSwitch(LinearLayout form, String label, boolean on,
            java.util.function.Consumer<Boolean> changed) {
        Switch control = new Switch(this);
        control.setText(label);
        control.setMinHeight(dp(48));
        control.setChecked(on);
        control.setOnCheckedChangeListener((view, enabled) -> changed.accept(enabled));
        add(form, control, 4);
        return control;
    }

    /**
     * How the timer sounds and looks, open to anyone: it asks for no screen
     * lock and never starts a parent session, so nothing that changes time
     * or limits belongs here. Matches the Windows Alerts &amp; countdown window.
     */
    private void showAlerts() {
        LinearLayout form = parentForm();
        sectionHeading(form, "Alert sounds");
        RadioGroup sounds = new RadioGroup(this);
        sounds.setContentDescription("Alert sounds");
        for (AlertSounds setting : AlertSounds.values()) {
            RadioButton choice = new RadioButton(this);
            choice.setId(View.generateViewId());
            choice.setText(setting.label);
            choice.setTextSize(16);
            choice.setTextColor(ink);
            choice.setMinHeight(dp(48));
            choice.setTag(setting);
            sounds.addView(choice, new RadioGroup.LayoutParams(
                    LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT));
            if (setting == preferences.alertSounds()) sounds.check(choice.getId());
        }
        add(form, sounds, 0);
        addNote(form, "Key moments chimes at Time\u2019s up and the final ten seconds. "
                + "All reminders chimes at every reminder. A spoken reminder replaces the chime. "
                + "Chimes use the notification sound, so silent mode and Do Not Disturb still apply.");
        Switch move = settingSwitch(form, "Play a click on move", preferences.moveSound(),
                enabled -> preferences.setMoveSound(enabled));
        move.setEnabled(preferences.alertSounds() != AlertSounds.OFF);
        sounds.setOnCheckedChangeListener((group, id) -> {
            AlertSounds setting = (AlertSounds) group.findViewById(id).getTag();
            preferences.setAlertSounds(setting);
            move.setEnabled(setting != AlertSounds.OFF);
        });
        settingSwitch(form, "Speak reminders", preferences.spoken(), enabled -> {
            preferences.setSpoken(enabled);
            TimerService connected = TimerService.connected();
            if (connected != null) connected.speechChanged();
        });
        Button hide = new Button(this);
        settingSwitch(form, "Show countdown over tracked apps", preferences.overlay(), enabled -> {
            preferences.setOverlay(enabled);
            UsageLog.append(this, enabled ? "Countdown over tracked apps shown"
                    : "Countdown over tracked apps hidden permanently");
            TimerService connected = TimerService.connected();
            if (connected != null) connected.countdownChanged();
            showHideButton(hide);
        });
        hide.setAllCaps(false);
        hide.setMinHeight(dp(48));
        hide.setOnClickListener(view -> {
            TimerService connected = TimerService.connected();
            if (connected != null) connected.toggleOverlayHidden();
            showHideButton(hide);
        });
        showHideButton(hide);
        add(form, hide, 8);
        addNote(form, "Time limits still apply, whatever you choose here.");
        new AlertDialog.Builder(this).setTitle("Alerts & countdown").setView(scrolled(form))
                .setPositiveButton("Close", null)
                .show();
    }

    private void showHideButton(Button hide) {
        TimerService service = TimerService.connected();
        hide.setText(service != null && service.overlayHidden() ? "Show overlay now" : "Hide overlay for 5 minutes");
        hide.setEnabled(service != null && preferences.overlay());
    }

    private static String healthIssueShort(TimerHealth.Issue issue) {
        switch (issue) {
            case USAGE_ACCESS_OFF: return "usage access is off";
            case ACCESSIBILITY_OFF: return "the accessibility service is off";
            case NOTIFICATIONS_OFF: return "timer notifications are off";
            case FREE_LANGUAGE_READER_OFF: return "the bonus-language reader is off";
            case FREE_LANGUAGE_NOTIFICATION_ACCESS_OFF: return "notification access for bonus languages is off";
            default: return "the timer last stopped without a clean shutdown";
        }
    }

    /** Current permission problems plus anything recorded for a parent to see. */
    private int parentHealthCount() {
        int count = TimerHealth.evaluate(ForegroundApp.hasAccess(this), TimerService.connected() != null,
                getSystemService(NotificationManager.class).areNotificationsEnabled(), false,
                preferences.freeLanguagesEnabled(),
                FreeLanguageAccessibilityService.connected() != null,
                MediaNotificationListener.hasAccess(this)).size();
        if (preferences.healthEvent() != null) count++;
        if (preferences.serviceRunning() && TimerService.connected() == null) count++;
        return count;
    }

    private void showTimerHealth() {
        boolean usageAccess = ForegroundApp.hasAccess(this);
        boolean connected = TimerService.connected() != null;
        boolean canNotify = getSystemService(NotificationManager.class).areNotificationsEnabled();
        boolean unclean = preferences.serviceRunning() && !connected;
        List<TimerHealth.Issue> issues = TimerHealth.evaluate(usageAccess, connected, canNotify, unclean,
                preferences.freeLanguagesEnabled(),
                FreeLanguageAccessibilityService.connected() != null,
                MediaNotificationListener.hasAccess(this));
        StringBuilder message = new StringBuilder();
        for (TimerHealth.Issue issue : issues) {
            if (message.length() > 0) message.append("\n\n");
            switch (issue) {
                case USAGE_ACCESS_OFF:
                    message.append("\u2022 Usage access is off, so the timer cannot tell which app is open. "
                            + "Fix: tap Allow usage access on the main screen, select Screen Session Timer, "
                            + "and permit usage access.");
                    break;
                case ACCESSIBILITY_OFF:
                    message.append("\u2022 The accessibility service is off, so the countdown overlay and "
                            + "screen lock are unavailable. Fix: tap Enable screen lock on the main screen, "
                            + "select Screen Session Timer, and turn the service on. If Android blocks it, "
                            + "use App info for restricted settings first.");
                    break;
                case NOTIFICATIONS_OFF:
                    message.append("\u2022 Timer notifications are off, so the countdown and warning "
                            + "notifications (including alert chimes) will not show. Fix: tap Allow timer "
                            + "notifications on the main screen and allow them.");
                    break;
                case FREE_LANGUAGE_READER_OFF:
                    message.append("\u2022 Bonus languages are on, but the bonus-language reader service "
                            + "is off, so videos count as usual. Fix: Parent controls \u2192 Limits "
                            + "\u2192 Bonus languages \u2192 Open accessibility settings, select "
                            + "\u201cScreen Session Timer bonus languages\u201d, and turn it on.");
                    break;
                case FREE_LANGUAGE_NOTIFICATION_ACCESS_OFF:
                    message.append("\u2022 Bonus languages are on, but notification access is off, so "
                            + "playing titles cannot be checked (captions still can). Fix: Parent "
                            + "controls \u2192 Limits \u2192 Bonus languages \u2192 Open notification "
                            + "access settings, and allow Screen Session Timer bonus languages.");
                    break;
                default:
                    message.append("\u2022 The timer service is not running and last stopped without a "
                            + "clean shutdown (device restart, app update, force-stop or crash). Turning "
                            + "the accessibility service back on restarts it; the current turn is kept.");
                    break;
            }
        }
        String event = preferences.healthEvent();
        if (event != null) {
            if (message.length() > 0) message.append("\n\n");
            message.append("Recorded ")
                    .append(DateUtils.formatDateTime(this, preferences.healthEventAt(),
                            DateUtils.FORMAT_SHOW_DATE | DateUtils.FORMAT_SHOW_TIME))
                    .append(": ").append(event);
        }
        if (message.length() == 0) {
            message.append("Everything the timer needs is on: usage access, the accessibility service "
                    + "and timer notifications. Nothing has been recorded since a parent last checked.");
        }
        AlertDialog.Builder dialog = new AlertDialog.Builder(this).setTitle("Timer health")
                .setMessage(message.toString())
                .setPositiveButton("OK", null)
                .setOnDismissListener(dismissed -> { if (parentSession) showParentControls(); });
        if (event != null) {
            dialog.setNeutralButton("Mark event as seen", (window, which) -> {
                preferences.clearHealthEvent();
                render();
            });
        }
        dialog.show();
    }

    private void editAutomaticUpdates() {
        boolean enabled = AndroidUpdates.enabled(this);
        boolean installsAllowed = getPackageManager().canRequestPackageInstalls();
        boolean[] returnToPanel = {true};
        new AlertDialog.Builder(this).setTitle("Automatic updates")
                .setMessage((enabled ? "Automatic updates are on. " : "Automatic updates are off. "
                                + "You can still check once now without turning them on. ")
                        + AndroidUpdates.summary(this)
                        + (!installsAllowed ? "\n\nAllow installs from this app to check for updates." : ""))
                .setPositiveButton(enabled ? "Turn off" : "Turn on", (window, which) -> {
                    AndroidUpdates.setEnabled(this, !enabled);
                    UsageLog.append(this, "Parent set automatic updates " + (!enabled ? "on" : "off"));
                    if (!enabled && !installsAllowed) {
                        returnToPanel[0] = false;
                        openUpdateInstallSettings();
                    }
                    render();
                })
                .setNeutralButton(installsAllowed ? "Check for updates now" : "Allow installs",
                        (window, which) -> {
                            returnToPanel[0] = false;
                            checkForUpdatesNow();
                        })
                .setNegativeButton("Close", null)
                .setOnDismissListener(dismissed -> {
                    if (returnToPanel[0] && parentSession) showParentControls();
                })
                .show();
    }

    /** One-off update check from Parent controls, automatic updates on or off. */
    private void checkForUpdatesNow() {
        if (!getPackageManager().canRequestPackageInstalls()) {
            boolean[] returnToPanel = {true};
            new AlertDialog.Builder(this).setTitle("Check for updates now")
                    .setMessage("Android needs you to allow installs from Screen Session Timer first. "
                            + "The check then runs once; automatic updates stay as they are.")
                    .setPositiveButton("Allow installs", (window, which) -> {
                        returnToPanel[0] = false;
                        awaitingManualUpdate = true;
                        openUpdateInstallSettings();
                    })
                    .setNegativeButton("Cancel", null)
                    .setOnDismissListener(dismissed -> {
                        if (returnToPanel[0] && parentSession) showParentControls();
                    })
                    .show();
            return;
        }
        AndroidUpdates.CheckResult result = AndroidUpdates.checkNow(this);
        showUpdateStatus(result == AndroidUpdates.CheckResult.ALREADY_CHECKING
                ? "A check is already under way.\n\n" : "");
    }

    private void showUpdateStatus(String prefix) {
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle("Check for updates now")
                .setMessage(prefix + AndroidUpdates.summary(this))
                .setPositiveButton("Close", null)
                .setNeutralButton("Approve install", (window, which) -> {
                    PendingIntent approval = AndroidUpdates.pendingApproval(this);
                    if (approval != null) {
                        try { approval.send(); } catch (PendingIntent.CanceledException expired) { render(); }
                    }
                })
                .setOnDismissListener(dismissed -> { if (parentSession) showParentControls(); })
                .show();
        Runnable poll = new Runnable() {
            @Override public void run() {
                if (!dialog.isShowing()) return;
                String automatic = AndroidUpdates.enabled(MainActivity.this)
                        ? "Automatic updates are on."
                        : "Automatic updates stay off; this was a one-off check.";
                dialog.setMessage(prefix + AndroidUpdates.summary(MainActivity.this) + "\n\n" + automatic);
                dialog.getButton(AlertDialog.BUTTON_NEUTRAL)
                        .setEnabled(AndroidUpdates.pendingApproval(MainActivity.this) != null);
                handler.postDelayed(this, 1_000);
            }
        };
        poll.run();
    }

    private void openUpdateInstallSettings() {
        awaitingInstallSettings = true;
        startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + getPackageName())));
    }

    private void editFamily() {
        FamilyNetwork.Link link = FamilyNetwork.Link.load(this);
        if (link != null) {
            String[] actions = {"Family devices", "Rename this device", "Copy family code", "Update passphrase on this device", "Leave family"};
            new AlertDialog.Builder(this).setTitle(link.displayName())
                    .setItems(actions, (dialog, which) -> {
                        if (which == 0) findFamilyDevices();
                        else if (which == 1) renameFamilyDevice(link);
                        else if (which == 2) getSystemService(ClipboardManager.class)
                                .setPrimaryClip(ClipData.newPlainText("Screen Session Timer family code", link.code()));
                        else if (which == 3) editFamilyPassphrase(link);
                        else if (FamilyNetwork.Link.remove(this)) { UsageLog.append(this, "Parent left the family network"); refreshFamilyService(); }
                        else familyMessage("The family link could not be removed.");
                    })
                    .setNegativeButton("Close", (dialog, which) -> returnToParentControls())
                    .setOnCancelListener(dialog -> returnToParentControls()).show();
            return;
        }
        editFamilyPassphrase(null);
    }

    private void renameFamilyDevice(FamilyNetwork.Link link) {
        LinearLayout form = settingsForm();
        addText(form, "Device name (leave blank to use the default)", 16, ink, false);
        EditText name = new EditText(this);
        name.setSingleLine();
        name.setText(link.displayName());
        name.setSelectAllOnFocus(true);
        form.addView(name);
        AlertDialog dialog = settingsDialog("Rename this device", form, "Rename");
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            try {
                FamilyNetwork.Link renamed = link.withName(name.getText().toString());
                if (!renamed.save(this)) { name.setError("The device name could not be saved."); return; }
                UsageLog.append(this, "Parent renamed this device on the family network");
                refreshFamilyService();
                dialog.dismiss();
                editFamily();
            } catch (IllegalArgumentException invalid) { name.setError(invalid.getMessage()); }
        });
    }

    private void editFamilyPassphrase(FamilyNetwork.Link current) {
        LinearLayout form = settingsForm();
        EditText code = new EditText(this);
        if (current == null) {
            addText(form, "Family code (leave blank to create a family)", 16, ink, false);
            code.setSingleLine();
            form.addView(code);
        } else addText(form, "Use the same family passphrase on all linked devices.", 16, ink, false);
        EditText passphrase = familyPassphrase(form);
        AlertDialog dialog = settingsDialog(current == null ? "Family network" : "Update family passphrase",
                form, current == null ? "Link" : "Save");
        Button linkButton = dialog.getButton(AlertDialog.BUTTON_POSITIVE);
        linkButton.setOnClickListener(view -> {
            String invite = code.getText().toString();
            String secret = passphrase.getText().toString();
            if (secret.length() < 12) { passphrase.setError("Use at least 12 characters."); return; }
            linkButton.setEnabled(false);
            new Thread(() -> {
                try {
                    FamilyNetwork.Link created = current == null ? FamilyNetwork.Link.create(invite, secret) : current.withPassphrase(secret);
                    String check = current == null && !invite.trim().isEmpty() ? FamilyNetwork.checkNearby(created) : "";
                    runOnUiThread(() -> {
                        if (!dialog.isShowing()) return;
                        linkButton.setEnabled(true);
                        switch (check) {
                            case "DENIED":
                                passphrase.setError("A linked device rejected this passphrase.");
                                familyMessage("Check the passphrase in Family network on the linked device.");
                                break;
                            case "WAIT": familyMessage("Wait a few seconds and try the passphrase again."); break;
                            case "UNAVAILABLE":
                                new AlertDialog.Builder(this).setTitle("Family network")
                                        .setMessage("No linked device could confirm the passphrase.")
                                        .setPositiveButton("Save anyway", (confirm, which) -> saveFamilyLink(created, dialog, false))
                                        .setNegativeButton("Cancel", null).show();
                                break;
                            default: saveFamilyLink(created, dialog, current != null); break;
                        }
                    });
                } catch (Exception error) {
                    runOnUiThread(() -> {
                        if (!dialog.isShowing()) return;
                        linkButton.setEnabled(true);
                        familyMessage("Check the family code and passphrase.");
                    });
                }
            }, "family-link").start();
        });
    }

    private void saveFamilyLink(FamilyNetwork.Link link, AlertDialog dialog, boolean updated) {
        if (!link.save(this)) { familyMessage("The family link could not be saved."); return; }
        UsageLog.append(this, updated ? "Parent updated the family passphrase" : "Parent linked this device to the family network");
        refreshFamilyService();
        dialog.dismiss();
        if (updated) familyMessage("The family passphrase on this device was updated.");
        else editFamily();
    }

    private void refreshFamilyService() {
        TimerService service = TimerService.connected();
        if (service != null) service.familySettingsChanged();
    }

    private EditText familyPassphrase(LinearLayout form) {
        String label = "Family passphrase";
        TextView caption = addText(form, label, 16, ink, false);
        EditText input = new EditText(this);
        input.setId(View.generateViewId());
        caption.setLabelFor(input.getId());
        input.setSingleLine();
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        form.addView(input);
        CheckBox show = new CheckBox(this);
        show.setText("Show passphrase");
        show.setOnCheckedChangeListener((button, visible) -> {
            input.setTransformationMethod(visible ? android.text.method.SingleLineTransformationMethod.getInstance()
                    : android.text.method.PasswordTransformationMethod.getInstance());
            input.setSelection(input.length());
        });
        form.addView(show);
        return input;
    }

    private void findFamilyDevices() {
        FamilyNetwork.Link link = FamilyNetwork.Link.load(this);
        if (link == null) return;
        LinearLayout panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        TextView count = addText(panel, "Looking for linked devices…", 15, muted, false);
        count.setPadding(dp(24), dp(8), dp(24), dp(8));
        ListView list = new ListView(this);
        int listHeight = Math.min(dp(288), getResources().getDisplayMetrics().heightPixels / 3);
        panel.addView(list, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, listHeight));
        Set<String> duplicateNames = new HashSet<>();
        ArrayAdapter<FamilyNetwork.Device> rows = new ArrayAdapter<FamilyNetwork.Device>(this, android.R.layout.simple_list_item_2, android.R.id.text1) {
            @Override public View getView(int position, View recycled, ViewGroup parent) {
                View view = super.getView(position, recycled, parent);
                FamilyNetwork.Device device = getItem(position);
                TextView title = view.findViewById(android.R.id.text1);
                boolean duplicate = duplicateNames.contains(device.name.toLowerCase(Locale.ROOT));
                title.setText(duplicate ? device.name + " (" + device.identity + ")" : device.name);
                TextView subtitle = view.findViewById(android.R.id.text2);
                String time = device.status.timeLeft();
                subtitle.setText(device.status.label() + (time.isEmpty() ? "" : " · " + time));
                subtitle.setTypeface(null, device.status.active() ? Typeface.BOLD : Typeface.NORMAL);
                subtitle.setTextColor(device.status.active() ? teal : muted);
                return view;
            }

            // Every device can be stopped now, including idle or disabled
            // ones; only setting time needs a current turn.
            @Override public boolean isEnabled(int position) { return true; }
            @Override public boolean areAllItemsEnabled() { return true; }
        };
        list.setAdapter(rows);
        AlertDialog picker = new AlertDialog.Builder(this).setTitle("Choose a family device").setView(panel)
                .setNegativeButton("Close", (dialog, which) -> returnToParentControls())
                .setOnCancelListener(dialog -> returnToParentControls()).show();
        list.setOnItemClickListener((parent, view, position, id) -> {
            FamilyNetwork.Device device = rows.getItem(position);
            picker.dismiss();
            editFamilyRemaining(link, device);
        });
        Runnable scan = new Runnable() {
            @Override public void run() {
                if (!picker.isShowing() || isFinishing()) return;
                if (!picker.getWindow().getDecorView().hasWindowFocus()) { handler.postDelayed(this, 1000); return; }
                new Thread(() -> {
                    List<FamilyNetwork.Device> devices;
                    try { devices = FamilyNetwork.findWithStatus(link); }
                    catch (Exception unavailable) { devices = java.util.Collections.emptyList(); }
                    List<FamilyNetwork.Device> found = devices;
                    runOnUiThread(() -> {
                        if (!picker.isShowing() || isFinishing()) return;
                        int active = 0;
                        Set<String> names = new HashSet<>();
                        duplicateNames.clear();
                        for (FamilyNetwork.Device device : found) {
                            if (device.status.active()) active++;
                            String name = device.name.toLowerCase(Locale.ROOT);
                            if (!names.add(name)) duplicateNames.add(name);
                        }
                        rows.setNotifyOnChange(false);
                        rows.clear();
                        rows.addAll(found);
                        rows.notifyDataSetChanged();
                        count.setText(found.isEmpty() ? "No linked devices found on this network." : active + " of " + found.size() + " active");
                        handler.postDelayed(this, 5000);
                    });
                }, "family-find").start();
            }
        };
        picker.setOnDismissListener(dialog -> handler.removeCallbacks(scan));
        handler.post(scan);
    }

    private void editFamilyRemaining(FamilyNetwork.Link link, FamilyNetwork.Device device) {
        LinearLayout form = settingsForm();
        EditText minutes = minutesField(form, "Minutes left in the current turn", 15);
        boolean canEdit = device.status.canEdit();
        minutes.setEnabled(canEdit);
        if (!canEdit) addText(form, "No current turn to edit. You can still stop this device now.", 15, muted, false);
        Button stop = button(form, "Stop now", 12, null);
        stop.setContentDescription("Stop " + device.name + " now");
        AlertDialog dialog = settingsDialog(device.name, form, "Apply", false);
        Button apply = dialog.getButton(AlertDialog.BUTTON_POSITIVE);
        apply.setEnabled(canEdit);
        apply.setOnClickListener(view -> {
            int amount = readMinutes(minutes, 0);
            if (amount < 0) return;
            apply.setEnabled(false);
            stop.setEnabled(false);
            new Thread(() -> {
                String response;
                try { response = FamilyNetwork.set(link, device, amount); }
                catch (Exception unavailable) { response = "UNAVAILABLE"; }
                String reply = response;
                runOnUiThread(() -> {
                    if (!dialog.isShowing() || isFinishing()) return;
                    if (reply.equals("APPLIED")) dialog.dismiss();
                    else { apply.setEnabled(canEdit); stop.setEnabled(true); }
                    familyReply(reply, false);
                });
            }, "family-set").start();
        });
        stop.setOnClickListener(view -> new AlertDialog.Builder(this)
                .setTitle("Stop " + device.name + " now?")
                .setMessage("It will sleep or lock in a few seconds, and its time remaining goes to zero with no buffer. After it is unlocked, the next turn can start.")
                .setPositiveButton("Stop now", (confirm, which) -> {
                    apply.setEnabled(false);
                    stop.setEnabled(false);
                    new Thread(() -> {
                        String response;
                        try { response = FamilyNetwork.stop(link, device); }
                        catch (Exception unavailable) { response = "UNAVAILABLE"; }
                        String reply = response;
                        runOnUiThread(() -> {
                            if (!dialog.isShowing() || isFinishing()) return;
                            if (reply.equals("APPLIED")) dialog.dismiss();
                            else { apply.setEnabled(canEdit); stop.setEnabled(true); }
                            familyReply(reply, true);
                        });
                    }, "family-stop").start();
                })
                .setNegativeButton("Cancel", null)
                .show());
    }

    private void familyReply(String reply, boolean stopping) {
        switch (reply) {
            case "APPLIED":
                // The device dialog has closed, so this ends the flow.
                new AlertDialog.Builder(this).setTitle("Family network")
                        .setMessage(stopping ? "Stopped. The device confirmed it is sleeping or locking now." : "Applied.")
                        .setPositiveButton("OK", null)
                        .setOnDismissListener(dismissed -> returnToParentControls()).show();
                break;
            case "NO_TURN": familyMessage("This device has no current turn to edit."); break;
            case "BUSY": familyMessage("That device is in parent settings right now. Nothing was queued; try again in a moment."); break;
            case "DENIED": familyMessage("The saved family credentials differ. Set the same passphrase on both devices in Family network."); break;
            case "WAIT": familyMessage("Too many attempts. Try again shortly."); break;
            default: familyMessage("Device unavailable or needs an update. No confirmation received; nothing was queued."); break;
        }
    }

    private void familyMessage(String message) {
        new AlertDialog.Builder(this).setTitle("Family network").setMessage(message).setPositiveButton("OK", null).show();
    }

    private boolean requireScreenLock() {
        if (!getSystemService(KeyguardManager.class).isDeviceSecure()) {
            new AlertDialog.Builder(this).setTitle("Parent controls unavailable")
                    .setMessage("Parent controls need a device screen lock (PIN, pattern or password) "
                            + "that only a parent knows. Set one in Android Settings, then try again. "
                            + "Without it, parent controls stay unavailable.")
                    .setPositiveButton("Open settings", (dialog, which) -> {
                        startActivity(new Intent(Settings.ACTION_SECURITY_SETTINGS));
                        if (this instanceof OverlayControls) finish();
                    })
                    .setNegativeButton("Cancel", (dialog, which) -> {
                        if (this instanceof OverlayControls) finish();
                    })
                    .setOnCancelListener(dialog -> {
                        if (this instanceof OverlayControls) finish();
                    })
                    .show();
            return false;
        }
        return true;
    }

    private void editBedtime() {
        if (!requireScreenLock()) return;
        BedtimeSchedule saved = preferences.bedtime();
        int[] minutes = {saved.start, saved.end};
        LinearLayout form = settingsForm();
        CheckBox enabled = new CheckBox(this);
        enabled.setText("Enable bedtime schedule");
        enabled.setChecked(saved.enabled);
        form.addView(enabled);
        Button start = bedtimeTimeButton(form, "Start", minutes, 0);
        Button end = bedtimeTimeButton(form, "End", minutes, 1);
        EditText buffer = minutesField(form, "Buffer after bedtime (+ minutes, 0 for none)", saved.bufferMinutes);
        start.setEnabled(saved.enabled);
        end.setEnabled(saved.enabled);
        buffer.setEnabled(saved.enabled);
        enabled.setOnCheckedChangeListener((button, checked) -> {
            start.setEnabled(checked);
            end.setEnabled(checked);
            buffer.setEnabled(checked);
        });
        AlertDialog dialog = settingsDialog("Bedtime schedule", form, "Save");
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            if (enabled.isChecked() && minutes[0] == minutes[1]) {
                new AlertDialog.Builder(this).setMessage("Choose different start and end times.")
                        .setPositiveButton("OK", null).show();
                return;
            }
            int bufferMinutes = enabled.isChecked() ? readMinutes(buffer, 0) : saved.bufferMinutes;
            if (bufferMinutes < 0) return;
            UsageLog.append(this, enabled.isChecked()
                    ? "Parent set bedtime " + bedtimeTimeLabel("", minutes[0]).trim() + "-"
                        + bedtimeTimeLabel("", minutes[1]).trim() + " + " + bufferMinutes + " buffer"
                    : "Parent disabled bedtime");
            preferences.setBedtime(enabled.isChecked()
                    ? new BedtimeSchedule(true, minutes[0], minutes[1], bufferMinutes)
                    : new BedtimeSchedule(false, saved.start, saved.end, saved.bufferMinutes));
            TimerService service = TimerService.connected();
            if (service != null) service.settingsChanged();
            render();
            dialog.dismiss();
        });
    }

    private void editDailyLimit() {
        if (!requireScreenLock()) return;
        LinearLayout form = settingsForm();
        CheckBox enabled = new CheckBox(this);
        enabled.setText("Enable daily limit");
        enabled.setChecked(preferences.dailyEnabled());
        form.addView(enabled);
        EditText hours = minutesField(form, "Hours per day", 0);
        java.text.NumberFormat format = java.text.NumberFormat.getNumberInstance();
        format.setMaximumFractionDigits(2);
        format.setGroupingUsed(false);
        hours.setText(format.format(preferences.dailyMinutes() / 60.0));
        hours.setInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_FLAG_DECIMAL);
        EditText buffer = minutesField(form, "Buffer after limit (+ minutes, 0 for none)", preferences.dailyBuffer());
        hours.setEnabled(enabled.isChecked());
        buffer.setEnabled(enabled.isChecked());
        enabled.setOnCheckedChangeListener((button, checked) -> {
            hours.setEnabled(checked);
            buffer.setEnabled(checked);
        });
        addText(form, "Total game and video time resets at midnight.", 15, muted, false);
        AlertDialog dialog = settingsDialog("Daily limit", form, "Save");
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            int minutes = preferences.dailyMinutes();
            if (enabled.isChecked()) {
                String input = hours.getText().toString().trim();
                java.text.ParsePosition position = new java.text.ParsePosition(0);
                Number value = format.parse(input, position);
                double quantity = value == null ? 0 : value.doubleValue();
                minutes = (int)Math.round(quantity * 60);
                if (position.getIndex() != input.length() || minutes < 1 || quantity > 24) {
                    hours.setError("Enter between 0.02 and 24 hours.");
                    return;
                }
            }
            int bufferMinutes = enabled.isChecked() ? readMinutes(buffer, 0) : preferences.dailyBuffer();
            if (bufferMinutes < 0) return;
            UsageLog.append(this, enabled.isChecked()
                    ? "Parent set daily limit " + minutes + " minutes + " + bufferMinutes + " buffer"
                    : "Parent disabled the daily limit");
            preferences.setDailyLimit(enabled.isChecked(), minutes, bufferMinutes);
            TimerService service = TimerService.connected();
            if (service != null) service.dailySettingsChanged();
            render();
            dialog.dismiss();
        });
    }

    private Button bedtimeTimeButton(LinearLayout form, String title, int[] minutes, int index) {
        return button(form, bedtimeTimeLabel(title, minutes[index]), 6, view ->
                new TimePickerDialog(this, (picker, hour, minute) -> {
                    minutes[index] = hour * 60 + minute;
                    ((Button)view).setText(bedtimeTimeLabel(title, minutes[index]));
                }, minutes[index] / 60, minutes[index] % 60, DateFormat.is24HourFormat(this)).show());
    }

    private String bedtimeTimeLabel(String title, int minutes) {
        Calendar time = Calendar.getInstance();
        time.set(Calendar.HOUR_OF_DAY, minutes / 60);
        time.set(Calendar.MINUTE, minutes % 60);
        return title + " " + DateFormat.getTimeFormat(this).format(time.getTime());
    }

    private void editTrackingDisable() {
        LinearLayout form = settingsForm();
        addText(form, "Disable for", 16, ink, true);
        LinearLayout row = new LinearLayout(this);
        row.setGravity(android.view.Gravity.CENTER_VERTICAL);
        form.addView(row);
        Button decrease = new Button(this);
        decrease.setText("−");
        decrease.setContentDescription("Decrease hours");
        row.addView(decrease, dp(48), dp(48));
        EditText hours = new EditText(this);
        hours.setInputType(InputType.TYPE_CLASS_NUMBER);
        hours.setText("1");
        hours.setGravity(android.view.Gravity.CENTER);
        hours.setId(View.generateViewId());
        row.addView(hours, dp(62), dp(48));
        Button increase = new Button(this);
        increase.setText("+");
        increase.setContentDescription("Increase hours");
        row.addView(increase, dp(48), dp(48));
        TextView unit = new TextView(this);
        unit.setText("hours");
        unit.setPadding(dp(8), 0, 0, 0);
        unit.setLabelFor(hours.getId());
        row.addView(unit);
        decrease.setOnClickListener(view -> adjustHours(hours, -1));
        increase.setOnClickListener(view -> adjustHours(hours, 1));

        Button indefinitely = button(form, "Disable until I turn it back on", 12, null);
        AlertDialog dialog = settingsDialog("Disable timer", form, "Disable");
        indefinitely.setOnClickListener(view -> {
            if (setTrackingDisabledUntil(TimerPreferences.UNTIL_ENABLED)) dialog.dismiss();
        });
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            int value = parseHours(hours);
            if (value < 1 || value > TimerPreferences.MAX_DISABLE_HOURS) {
                hours.setError("Enter 1 to " + TimerPreferences.MAX_DISABLE_HOURS + " hours.");
                return;
            }
            if (setTrackingDisabledUntil(System.currentTimeMillis() + value * 3_600_000L)) dialog.dismiss();
        });
    }

    private boolean setTrackingDisabledUntil(long until) {
        if (!preferences.setDisabledUntil(until)) {
            new AlertDialog.Builder(this).setMessage("Could not save the timer setting.")
                    .setPositiveButton("OK", null).show();
            return false;
        }
        UsageLog.append(this, until == 0 ? "Parent enabled the timer"
                : until == TimerPreferences.UNTIL_ENABLED ? "Parent disabled the timer until turned back on"
                : "Parent disabled the timer until " + DateUtils.formatDateTime(this, until,
                        DateUtils.FORMAT_SHOW_DATE | DateUtils.FORMAT_SHOW_TIME));
        TimerService service = TimerService.connected();
        if (service != null) service.settingsChanged();
        render();
        return true;
    }

    private static int parseHours(EditText hours) {
        try { return Integer.parseInt(hours.getText().toString()); }
        catch (NumberFormatException invalid) { return -1; }
    }

    private static void adjustHours(EditText hours, int change) {
        int value = Math.max(1, Math.min(TimerPreferences.MAX_DISABLE_HOURS, parseHours(hours)));
        hours.setText(String.valueOf(Math.max(1, Math.min(TimerPreferences.MAX_DISABLE_HOURS, value + change))));
    }

    private void editDefaults() {
        if (!requireScreenLock()) return;
        LinearLayout form = settingsForm();
        CheckBox enabled = new CheckBox(this);
        enabled.setText("Enable watch and play limit");
        enabled.setChecked(preferences.watchLimit());
        form.addView(enabled);
        EditText soft = minutesField(form, "Session time (minutes)", preferences.soft());
        EditText buffer = minutesField(form, "Buffer after time’s up (+ minutes, 0 for none)", preferences.sessionBuffer());
        soft.setEnabled(enabled.isChecked());
        buffer.setEnabled(enabled.isChecked());
        enabled.setOnCheckedChangeListener((button, checked) -> {
            soft.setEnabled(checked);
            buffer.setEnabled(checked);
        });
        AlertDialog dialog = settingsDialog("Session limit", form, "Save");
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            boolean watchLimit = enabled.isChecked();
            int first = watchLimit ? readMinutes(soft, 1) : preferences.soft();
            int bufferMinutes = watchLimit ? readMinutes(buffer, 0) : preferences.sessionBuffer();
            if (first < 0 || bufferMinutes < 0) return;
            if (first + bufferMinutes > TimerSession.MAX_MINUTES) {
                buffer.setError("Session time plus buffer must be at most " + TimerSession.MAX_MINUTES + " minutes.");
                return;
            }
            boolean limitsChanged = first != preferences.soft() || bufferMinutes != preferences.sessionBuffer();
            UsageLog.append(this, watchLimit
                    ? "Parent set session limit " + first + " minutes + " + bufferMinutes + " buffer"
                    : "Parent disabled the watch and play limit");
            preferences.save(first, bufferMinutes, preferences.overlay(), watchLimit);
            TimerService service = TimerService.connected();
            if (service != null) {
                if (watchLimit && limitsChanged) service.sessionLimitsChanged();
                else service.settingsChanged();
            }
            render();
            dialog.dismiss();
        });
    }

    private void editRemaining(TimerService service) {
        LinearLayout form = settingsForm();
        int current = (int)((service.remaining() + TimerSession.MINUTE_MS - 1) / TimerSession.MINUTE_MS);
        EditText minutes = minutesField(form, "Minutes until it’s time to stop", current);
        AlertDialog dialog = settingsDialog("Set time remaining", form, "Save");
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            int remaining = readMinutes(minutes, 0);
            if (remaining < 0) return;
            if (service == TimerService.connected()) service.setRemaining(remaining);
            render();
            dialog.dismiss();
        });
    }

    private LinearLayout settingsForm() {
        LinearLayout form = new LinearLayout(this);
        form.setOrientation(LinearLayout.VERTICAL);
        form.setPadding(dp(24), 0, dp(24), 0);
        return form;
    }

    private AlertDialog settingsDialog(String title, LinearLayout form, String positive) {
        return settingsDialog(title, form, positive, true);
    }

    private AlertDialog settingsDialog(String title, LinearLayout form, String positive, boolean returnToPanel) {
        ScrollView scroll = new ScrollView(this);
        scroll.addView(form);
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle(title).setView(scroll)
                .setPositiveButton(positive, null).setNegativeButton("Cancel", null).show();
        // Back to Parent controls afterwards, without confirming the screen
        // lock again. Family dialogs chain into each other, so they opt out.
        if (returnToPanel && parentSession && !title.equals("Family network")
                && !title.equals("Rename this device") && !title.equals("Update family passphrase"))
            dialog.setOnDismissListener(dismissed -> { if (parentSession) showParentControls(); });
        return dialog;
    }

    /**
     * Bonus languages on this device: off by default. Detection is inference
     * from visible captions and the playing title, in the
     * apps chosen here only; unknown is premium, bedtime still applies.
     */
    private void showFreeLanguages() {
        if (!requireScreenLock()) return;
        LinearLayout form = settingsForm();
        boolean[] enabled = {preferences.freeLanguagesEnabled()};
        Map<String, Integer> languages = new TreeMap<>(preferences.languageLimits());
        Set<String> apps = new HashSet<>(preferences.freeLanguageApps());
        Switch toggle = new Switch(this);
        toggle.setText("Enable bonus languages on this device");
        toggle.setMinHeight(dp(48));
        toggle.setChecked(enabled[0]);
        toggle.setOnCheckedChangeListener((view, checked) -> enabled[0] = checked);
        add(form, toggle, 4);
        addNote(form, "Each language you add has its own time, or no limit. Games and videos in "
                + "every other language are premium: they share the session and daily limits. "
                + "When a language\u2019s own time runs out, its videos keep playing and use premium time. "
                + "Bedtime applies to everything, and a video whose language cannot be told is premium.");
        sectionHeading(form, "Your bonus languages");
        TextView languagesSummary = addText(form, "", 15, muted, false);
        LinearLayout rows = new LinearLayout(this);
        rows.setOrientation(LinearLayout.VERTICAL);
        add(form, rows, 8);
        Runnable[] refreshLanguages = new Runnable[1];
        refreshLanguages[0] = () -> {
            rows.removeAllViews();
            languagesSummary.setText(languages.isEmpty() ? "None chosen yet." : "Tap a language to set its time. "
                    + (preferences.watchLimit() ? "A new turn or a five-minute break gives the time back, "
                            + "until the daily limit is used up." : "The time comes back at midnight.")
                    + (preferences.watchLimit() || preferences.dailyEnabled() ? "" : " The session and daily "
                            + "limits are both off, so videos do not stop when it runs out."));
            for (Map.Entry<String, Integer> language : languages.entrySet()) {
                String name = FreeLanguage.languageName(language.getKey());
                String time = languageTimeLabel(language.getValue());
                rows.addView(hairline(), new LinearLayout.LayoutParams(
                        LinearLayout.LayoutParams.MATCH_PARENT, dp(1)));
                add(rows, panelRow(0, name, time, name + ", " + time,
                        () -> editLanguageTime(language.getKey(), languages, refreshLanguages[0])), 0);
            }
        };
        refreshLanguages[0].run();
        button(form, "Choose languages", 8, view -> chooseFreeLanguages(languages, refreshLanguages[0]));
        addNote(form, "Spanish, French, German, Portuguese, Italian and Dutch are recognised only "
                + "while captions are showing. The others are also recognised from the video\u2019s title.");
        TextView appsSummary = addText(form, "", 15, muted, false);
        Runnable refreshApps = () -> appsSummary.setText("Apps: " + freeAppNames(apps));
        refreshApps.run();
        button(form, "Choose apps", 8, view -> chooseFreeApps(apps, refreshApps));
        sectionHeading(form, "Setup");
        addNote(form, "Two one-time Android settings let the timer tell the language. "
                + "The bonus-language reader looks at visible captions and titles only inside "
                + "the apps chosen above, never password fields or other apps; the text is "
                + "checked on this device and discarded, and only the verdict (for example "
                + "\u201cHebrew captions detected\u201d) reaches the usage log. Notification access "
                + "lets it see the playing video\u2019s title; notifications themselves are never read. "
                + "Without either, every video is premium.");
        // Kept current by render(), so it is right on return from Settings.
        freeLanguageSetup = addText(form, freeLanguageSetupStatus(), 15, ink, true);
        button(form, "Open accessibility settings", 8,
                view -> startActivity(new Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)));
        button(form, "Open notification access settings", 8,
                view -> startActivity(new Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)));
        AlertDialog dialog = settingsDialog("Bonus languages", form, "Save");
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            if (enabled[0] && languages.isEmpty()) {
                languagesSummary.setText("Choose at least one language, such as Hebrew.");
                return;
            }
            if (enabled[0] && apps.isEmpty()) {
                appsSummary.setText("Choose at least one app.");
                return;
            }
            preferences.saveFreeLanguages(enabled[0], languages, apps);
            UsageLog.append(this, enabled[0]
                    ? "Parent set bonus languages: " + FreeLanguage.describe(languages)
                    : "Parent turned bonus languages off");
            TimerService service = TimerService.connected();
            if (service != null) service.settingsChanged();
            render();
            dialog.dismiss();
        });
    }

    private boolean installed(String app) {
        try {
            getPackageManager().getApplicationInfo(app, 0);
            return true;
        } catch (android.content.pm.PackageManager.NameNotFoundException notInstalled) {
            return false;
        }
    }

    private String freeAppNames(Set<String> apps) {
        TrackedApps tracked = new TrackedApps(this);
        List<String> names = new ArrayList<>();
        for (String app : apps) if (installed(app)) names.add(tracked.label(app));
        if (names.isEmpty()) return "none chosen yet";
        java.util.Collections.sort(names, String.CASE_INSENSITIVE_ORDER);
        return String.join(", ", names);
    }

    private String freeLanguageSetupStatus() {
        return "Bonus-language reader: " + (FreeLanguageAccessibilityService.connected() != null ? "on" : "off")
                + "\nNotification access: " + (MediaNotificationListener.hasAccess(this) ? "allowed" : "not allowed");
    }

    private String languageTimeLabel(int minutes) {
        return minutes == 0 ? "Unlimited" : minutes + (minutes == 1 ? " minute" : " minutes")
                + (preferences.watchLimit() ? " a turn" : " a day");
    }

    private void editLanguageTime(String code, Map<String, Integer> languages, Runnable refresh) {
        LinearLayout form = settingsForm();
        int saved = languages.get(code);
        RadioGroup choice = new RadioGroup(this);
        RadioButton unlimited = new RadioButton(this);
        unlimited.setId(View.generateViewId());
        unlimited.setText("Unlimited");
        unlimited.setMinHeight(dp(48));
        RadioButton limited = new RadioButton(this);
        limited.setId(View.generateViewId());
        limited.setText("Limited time");
        limited.setMinHeight(dp(48));
        choice.addView(unlimited);
        choice.addView(limited);
        choice.check(saved == 0 ? unlimited.getId() : limited.getId());
        add(form, choice, 4);
        EditText minutes = minutesField(form, preferences.watchLimit() ? "Minutes a turn" : "Minutes a day",
                saved == 0 ? FreeLanguage.DEFAULT_MINUTES : saved);
        minutes.setEnabled(saved != 0);
        choice.setOnCheckedChangeListener((group, checked) -> minutes.setEnabled(checked == limited.getId()));
        AlertDialog dialog = settingsDialog("Time for " + FreeLanguage.languageName(code), form, "Done", false);
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            int value = limited.isChecked() ? readMinutes(minutes, 1) : 0;
            if (value < 0) return;
            languages.put(code, value);
            refresh.run();
            dialog.dismiss();
        });
    }

    private void chooseFreeLanguages(Map<String, Integer> languages, Runnable refresh) {
        List<String> labels = new ArrayList<>();
        for (String code : FreeLanguage.OFFERED_CODES)
            labels.add(FreeLanguage.languageName(code));
        Set<String> codes = new HashSet<>(languages.keySet());
        chooseSeveral("Choose languages", FreeLanguage.OFFERED_CODES, labels, codes, () -> {
            languages.keySet().retainAll(codes);
            for (String code : codes) languages.putIfAbsent(code, 0);
            refresh.run();
        });
    }

    private void chooseFreeApps(Set<String> apps, Runnable refresh) {
        TrackedApps tracked = new TrackedApps(this);
        List<String> available = new ArrayList<>();
        for (String app : FreeLanguage.DEFAULT_APPS) if (installed(app)) available.add(app);
        // An app that counts by itself has no tick, so it must be offered here too.
        List<String> others = tracked.videoApps();
        others.addAll(tracked.extras());
        for (String app : others)
            if (!available.contains(app) && installed(app)) available.add(app);
        List<String> labels = new ArrayList<>();
        for (String app : available) labels.add(tracked.label(app));
        chooseSeveral("Choose apps", available, labels, apps, refresh);
    }

    /** A tick list that changes the selection on Done only. (A dialog message would hide the list.) */
    private void chooseSeveral(String title, List<String> values, List<String> labels,
            Set<String> selected, Runnable refresh) {
        boolean[] checked = new boolean[values.size()];
        for (int i = 0; i < checked.length; i++) checked[i] = selected.contains(values.get(i));
        new AlertDialog.Builder(this).setTitle(title)
                .setMultiChoiceItems(labels.toArray(new String[0]), checked,
                        (window, which, isChecked) -> checked[which] = isChecked)
                .setPositiveButton("Done", (window, which) -> {
                    for (int i = 0; i < checked.length; i++) {
                        if (checked[i]) selected.add(values.get(i));
                        else selected.remove(values.get(i));
                    }
                    refresh.run();
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private EditText minutesField(LinearLayout form, String label, int value) {
        TextView caption = addText(form, label, 16, ink, false);
        EditText input = new EditText(this);
        input.setId(View.generateViewId());
        caption.setLabelFor(input.getId());
        input.setInputType(InputType.TYPE_CLASS_NUMBER);
        input.setText(String.valueOf(value));
        form.addView(input);
        return input;
    }

    private static int readMinutes(EditText input, int min) {
        try {
            int value = Integer.parseInt(input.getText().toString());
            if (value >= min && value <= TimerSession.MAX_MINUTES) return value;
        } catch (NumberFormatException ignored) { }
        input.setError("Enter " + min + " to " + TimerSession.MAX_MINUTES + " minutes.");
        return -1;
    }

    /**
     * The usage log viewer, inside the credential-gated Parent controls.
     * Two views of the same log: Sessions (what was used, from when to
     * when, most recent first, grouped by day) and the Raw log (every
     * event, newest first, under date headings). It refreshes itself
     * while open, so it never sits showing a stale snapshot.
     */
    private void showLogs() {
        boolean[] sessionsView = {true};
        TextView text = new TextView(this);
        text.setTextSize(14);
        text.setTextColor(ink);
        text.setTextIsSelectable(true);
        text.setPadding(dp(16), dp(12), dp(16), dp(12));
        ScrollView scroll = new ScrollView(this);
        scroll.addView(text);
        // New lines arrive at the top, so a reader who has scrolled down
        // stays on the same lines.
        text.addOnLayoutChangeListener((view, left, top, right, bottom, oldLeft, oldTop, oldRight, oldBottom) -> {
            int added = (bottom - top) - (oldBottom - oldTop);
            if (added != 0 && scroll.getScrollY() > 0) scroll.scrollBy(0, added);
        });
        LinearLayout toggle = new LinearLayout(this);
        toggle.setOrientation(LinearLayout.HORIZONTAL);
        toggle.setPadding(dp(12), dp(8), dp(12), 0);
        Button sessionsTab = new Button(this);
        sessionsTab.setText("Sessions");
        sessionsTab.setContentDescription("Sessions, most recent first, grouped by day");
        Button rawTab = new Button(this);
        rawTab.setText("Raw log");
        rawTab.setContentDescription("Raw log entries, newest first, grouped by day");
        for (Button tab : new Button[] { sessionsTab, rawTab }) {
            tab.setAllCaps(false);
            tab.setTextSize(14);
            tab.setMinHeight(dp(48));
            LinearLayout.LayoutParams half = new LinearLayout.LayoutParams(
                    0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            half.setMargins(dp(4), 0, dp(4), 0);
            toggle.addView(tab, half);
        }
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.addView(toggle);
        body.addView(scroll);
        // The log can reach 2 MB, so read and lay it out again only when it
        // changed, or once a minute for the time so far of a running session.
        String[] shownFor = {null};
        Runnable refresh = () -> {
            String current = sessionsView[0] + " " + System.currentTimeMillis() / 60_000
                    + " " + UsageLog.stamp(this);
            if (current.equals(shownFor[0])) return;
            shownFor[0] = current;
            String shown = logViewText(sessionsView[0]);
            if (!shown.contentEquals(text.getText())) {
                text.setText(boldDayHeadings(shown));
                text.setTypeface(sessionsView[0] ? Typeface.DEFAULT : Typeface.MONOSPACE);
                text.setContentDescription(sessionsView[0]
                        ? "Sessions, most recent first, grouped by day"
                        : "Raw log entries, newest first, grouped by day");
                styleLogTab(sessionsTab, sessionsView[0]);
                styleLogTab(rawTab, !sessionsView[0]);
            }
        };
        sessionsTab.setOnClickListener(view -> { sessionsView[0] = true; scroll.scrollTo(0, 0); refresh.run(); });
        rawTab.setOnClickListener(view -> { sessionsView[0] = false; scroll.scrollTo(0, 0); refresh.run(); });
        refresh.run();
        AlertDialog dialog = new AlertDialog.Builder(this)
                .setTitle("Usage log")
                .setView(body)
                .setPositiveButton("Close", null)
                .setNeutralButton("Copy", (window, which) -> {
                    try {
                        getSystemService(ClipboardManager.class).setPrimaryClip(
                                ClipData.newPlainText("Screen Session Timer usage log", text.getText().toString()));
                    } catch (RuntimeException error) {
                        new AlertDialog.Builder(this).setMessage("The log could not be copied.")
                                .setPositiveButton("OK", null).show();
                    }
                })
                .setNegativeButton("Clear log", null)
                .setOnDismissListener(dismissed -> { if (parentSession) showParentControls(); })
                .create();
        dialog.show();
        Runnable live = new Runnable() {
            @Override public void run() {
                // A rotated or closed activity leaves its dialog "showing".
                if (!dialog.isShowing() || isDestroyed()) return;
                refresh.run();
                handler.postDelayed(this, 2000);
            }
        };
        handler.postDelayed(live, 2000);
        dialog.getButton(AlertDialog.BUTTON_NEGATIVE).setOnClickListener(view ->
                new AlertDialog.Builder(this)
                        .setMessage("Clear the whole usage log on this device?")
                        .setPositiveButton("Clear log", (window, which) -> {
                            UsageLog.clear(this);
                            UsageLog.append(this, "Parent cleared the usage log");
                            refresh.run();
                        })
                        .setNegativeButton("Cancel", null)
                        .show());
    }

    // The same outlined shape as the quick-action chips; the open view is
    // filled as well as bold, so the choice doesn't rest on color alone.
    private void styleLogTab(Button tab, boolean open) {
        GradientDrawable outline = new GradientDrawable();
        outline.setCornerRadius(dp(24));
        outline.setStroke(dp(1), open ? teal : hairline);
        if (open) outline.setColor(cardTint);
        tab.setBackground(outline);
        tab.setTextColor(open ? teal : ink);
        tab.setTypeface(null, open ? Typeface.BOLD : Typeface.NORMAL);
        tab.setSelected(open);
    }

    private static final java.util.regex.Pattern DAY_HEADING = java.util.regex.Pattern.compile(
            "(?m)^(?:Today — |Yesterday — )?[A-Z][a-z]{2} \\d{1,2} [A-Z][a-z]{2} \\d{4}$");

    private static CharSequence boldDayHeadings(String shown) {
        android.text.SpannableString styled = new android.text.SpannableString(shown);
        java.util.regex.Matcher heading = DAY_HEADING.matcher(shown);
        while (heading.find())
            styled.setSpan(new android.text.style.StyleSpan(Typeface.BOLD), heading.start(), heading.end(),
                    android.text.Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        return styled;
    }

    private String logViewText(boolean sessions) {
        String entries = UsageLog.readAll(this);
        if (sessions) return SessionLog.renderSessions(entries, java.time.LocalDateTime.now());
        String shown = SessionLog.renderRaw(entries);
        // Newest first, so the clipboard cap cuts the oldest end.
        if (shown.length() <= UsageLog.VIEW_CHARS) return shown;
        int cut = shown.lastIndexOf('\n', UsageLog.VIEW_CHARS);
        return shown.substring(0, cut < 0 ? UsageLog.VIEW_CHARS : cut)
                + "\n\nOlder entries stay on this device.";
    }

    /** What already counts comes first, so an unticked list does not read as nothing counted. */
    private void chooseApps() {
        TrackedApps tracked = new TrackedApps(this);
        Set<String> selected = new HashSet<>(tracked.extras());
        LinearLayout form = settingsForm();
        sectionHeading(form, "Counted automatically");
        addNote(form, ParentPanelText.AUTOMATIC_APPS_NOTE);
        List<String> automatic = new ArrayList<>();
        for (ApplicationInfo app : tracked.automaticApps()) automatic.add(tracked.label(app));
        addText(form, ParentPanelText.automaticApps(automatic), 15, ink, true);
        sectionHeading(form, "Also count (optional)");
        addNote(form, ParentPanelText.EXTRA_APPS_NOTE);
        for (ApplicationInfo app : tracked.selectableApps()) {
            CheckBox box = new CheckBox(this);
            box.setText(tracked.label(app));
            box.setTextSize(16);
            box.setMinHeight(dp(48));
            box.setChecked(selected.contains(app.packageName));
            box.setOnCheckedChangeListener((view, checked) -> {
                if (checked) selected.add(app.packageName);
                else selected.remove(app.packageName);
            });
            add(form, box, 0);
        }
        AlertDialog dialog = settingsDialog("Tracked apps", form, "Save");
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(view -> {
            tracked.saveExtras(selected);
            UsageLog.append(this, "Parent changed additional tracked apps (" + selected.size() + " chosen)");
            dialog.dismiss();
        });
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

    private void alignWithIcon(Button button) {
        button.setGravity(Gravity.START | Gravity.CENTER_VERTICAL);
        button.setPaddingRelative(dp(16), 0, dp(16), 0);
        button.setCompoundDrawablePadding(dp(10));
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
