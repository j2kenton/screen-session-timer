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
import android.content.pm.ApplicationInfo;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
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
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.Calendar;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;

public class MainActivity extends Activity {
    public static final class OverlayControls extends MainActivity { }

    private static final int INK = Color.rgb(24, 48, 47);
    private static final int MUTED = Color.rgb(65, 90, 87);
    private static final int TEAL = Color.rgb(23, 88, 85);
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
    private Button alertSounds;
    private CheckBox moveSound;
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
    private TimerPreferences preferences;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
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
        countdown = addText(card, TimerSession.format(preferences.soft() * TimerSession.MINUTE_MS), 54, TEAL, true);
        status = addText(card, "", 16, INK, false);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        healthWarning = addText(card, "", 15, Color.rgb(140, 60, 20), true);
        healthWarning.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        healthWarning.setVisibility(View.GONE);

        Switch voice = new Switch(this);
        voice.setText("Speak reminders");
        voice.setMinHeight(dp(48));
        voice.setChecked(preferences.spoken());
        voice.setOnCheckedChangeListener((control, enabled) -> {
            preferences.setSpoken(enabled);
            TimerService service = TimerService.connected();
            if (service != null) service.settingsChanged();
        });
        add(page, voice, 12);
        alertSounds = button(page, "", 4, view -> chooseAlertSounds());
        moveSound = new CheckBox(this);
        moveSound.setText("Play a click on move");
        moveSound.setMinHeight(dp(48));
        moveSound.setChecked(preferences.moveSound());
        moveSound.setOnCheckedChangeListener((control, enabled) -> preferences.setMoveSound(enabled));
        add(page, moveSound, 0);
        refreshSoundControls();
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
        divider.setBackgroundColor(Color.rgb(206, 220, 217));
        LinearLayout.LayoutParams line = new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(1));
        line.topMargin = dp(12);
        page.addView(divider, line);
        finishUpdate = button(page, "Approve app update", 12, view -> {
            PendingIntent approval = AndroidUpdates.pendingApproval(this);
            if (approval != null) {
                try { approval.send(); } catch (PendingIntent.CanceledException expired) { render(); }
            }
        });
        parentControls = button(page, "Parent controls", 12, view -> authenticateParent());
        parentControls.setGravity(Gravity.START | Gravity.CENTER_VERTICAL);
        parentControls.setPaddingRelative(dp(16), 0, dp(16), 0);
        parentControls.setCompoundDrawablePadding(dp(10));
        parentLockNotice = addText(page,
                "Parent controls are unavailable until a parent-only device PIN or screen lock is set.",
                15, MUTED, false);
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
        finishUpdate.setVisibility(AndroidUpdates.pendingApproval(this) == null ? View.GONE : View.VISIBLE);
        TimerService service = TimerService.connected();
        boolean connected = service != null;
        boolean hasUsageAccess = ForegroundApp.hasAccess(this);
        boolean canNotify = getSystemService(NotificationManager.class).areNotificationsEnabled();
        boolean armed = connected && service.isArmed();
        List<TimerHealth.Issue> issues = TimerHealth.evaluate(hasUsageAccess, connected, canNotify, false);
        if (issues.isEmpty()) {
            healthWarning.setVisibility(View.GONE);
        } else {
            StringBuilder warning = new StringBuilder("Needs attention: ");
            for (int index = 0; index < issues.size(); index++) {
                if (index > 0) warning.append("; ");
                warning.append(healthIssueShort(issues.get(index)));
            }
            warning.append(". A parent can check Parent controls \u2192 Timer health.");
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
        else if (overdue && !service.sessionExpired()) message = "Buffer time. Countdown to screen lock.";
        else message = service.status();
        setText(status, message);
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
            parentSession = true; showParentControls();
        } else {
            UsageLog.append(this, "Parent controls unlock not completed");
            if (this instanceof OverlayControls) finish();
        }
    }

    private void showParentControls() {
        // Defence in depth: never show the menu if the lock was removed meanwhile.
        if (!getSystemService(KeyguardManager.class).isDeviceSecure()) {
            requireScreenLock();
            return;
        }
        TimerService service = TimerService.connected();
        boolean armed = service != null && service.isArmed();
        boolean disabled = TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis());
        String[] localChoices;
        if (disabled) localChoices = new String[] { "Enable timer now", "Bedtime schedule", "Daily limit", "Limits and countdown", "Choose additional apps" };
        else if (!preferences.watchLimit()) localChoices = new String[] {
                "Disable timer", "Bedtime schedule", "Daily limit", "Limits and countdown", "Choose additional apps" };
        else if (armed) localChoices = new String[] { "Disable timer", "Bedtime schedule", "Daily limit", "Limits and countdown", "Choose additional apps",
                "Set time remaining", "Start new turn", "End session", "Run one-minute test" };
        else localChoices = new String[] { "Disable timer", "Bedtime schedule", "Daily limit", "Limits and countdown", "Choose additional apps",
                "Start new turn", "Run one-minute test" };
        List<String> entries = new ArrayList<>(Arrays.asList(localChoices));
        entries.add("Free languages");
        entries.add("Family network");
        int healthCount = parentHealthCount();
        entries.add(healthCount == 0 ? "Timer health" : "Timer health (" + healthCount + " to check)");
        entries.add("Automatic updates");
        entries.add("Check for updates now");
        entries.add("View logs");
        if (FamilyNetwork.Link.load(this) != null) entries.add("Set time remaining on another device");
        entries.add("Close parent controls");
        String[] choices = entries.toArray(new String[0]);
        AlertDialog.Builder menu = new AlertDialog.Builder(this).setTitle("Parent controls").setItems(choices, (dialog, which) -> {
            if (choices[which].startsWith("Timer health")) {
                if (requireScreenLock()) showTimerHealth();
                return;
            }
            switch (choices[which]) {
                case "Disable timer": if (requireScreenLock()) editTrackingDisable(); break;
                case "Enable timer now":
                    if (requireScreenLock()) { setTrackingDisabledUntil(0); showParentControls(); }
                    break;
                case "Bedtime schedule": editBedtime(); break;
                case "Daily limit": editDailyLimit(); break;
                case "Limits and countdown": editDefaults(); break;
                case "Choose additional apps": chooseApps(); break;
                case "Set time remaining": editRemaining(service); break;
                case "Free languages": showFreeLanguages(); break;
                case "Close parent controls":
                    parentSession = false;
                    if (this instanceof OverlayControls) finish();
                    break;
                case "Family network": if (requireScreenLock()) editFamily(); break;
                case "Automatic updates": if (requireScreenLock()) editAutomaticUpdates(); break;
                case "View logs": if (requireScreenLock()) showLogs(); break;
                case "Check for updates now": if (requireScreenLock()) checkForUpdatesNow(); break;
                case "Set time remaining on another device": if (requireScreenLock()) findFamilyDevices(); break;
                case "Start new turn": startSession(false); showParentControls(); break;
                case "End session": service.stop(); render(); showParentControls(); break;
                case "Run one-minute test": startSession(true); showParentControls(); break;
                default: break;
            }
        });
        if (this instanceof OverlayControls)
            menu.setNegativeButton("Back to game or video", (dialog, which) -> { parentSession = false; finish(); })
                    .setOnCancelListener(dialog -> { parentSession = false; finish(); });
        // Leaving the menu with Back or a tap outside closes Parent controls too.
        else menu.setOnCancelListener(dialog -> parentSession = false);
        menu.show();
    }

    private void chooseAlertSounds() {
        AlertSounds current = preferences.alertSounds();
        String[] labels = new String[AlertSounds.values().length];
        for (AlertSounds setting : AlertSounds.values()) labels[setting.ordinal()] = setting.label;
        new AlertDialog.Builder(this).setTitle("Alert sounds")
                .setMessage("Key moments chimes at Time\u2019s up and the final ten seconds. "
                        + "All reminders chimes at every reminder. A spoken reminder replaces the chime. "
                        + "Chimes use the notification sound, so silent mode and Do Not Disturb still apply.")
                .setSingleChoiceItems(labels, current.ordinal(), (dialog, which) -> {
                    preferences.setAlertSounds(AlertSounds.values()[which]);
                    refreshSoundControls();
                    dialog.dismiss();
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void refreshSoundControls() {
        AlertSounds sounds = preferences.alertSounds();
        alertSounds.setText("Alert sounds: " + sounds.label);
        alertSounds.setContentDescription("Alert sounds, " + sounds.label + ". Tap to change.");
        moveSound.setEnabled(sounds != AlertSounds.OFF);
    }

    private static String healthIssueShort(TimerHealth.Issue issue) {
        switch (issue) {
            case USAGE_ACCESS_OFF: return "usage access is off";
            case ACCESSIBILITY_OFF: return "the accessibility service is off";
            case NOTIFICATIONS_OFF: return "timer notifications are off";
            default: return "the timer last stopped without a clean shutdown";
        }
    }

    /** Current permission problems plus anything recorded for a parent to see. */
    private int parentHealthCount() {
        int count = TimerHealth.evaluate(ForegroundApp.hasAccess(this), TimerService.connected() != null,
                getSystemService(NotificationManager.class).areNotificationsEnabled(), false).size();
        if (preferences.healthEvent() != null) count++;
        if (preferences.serviceRunning() && TimerService.connected() == null) count++;
        return count;
    }

    private void showTimerHealth() {
        boolean usageAccess = ForegroundApp.hasAccess(this);
        boolean connected = TimerService.connected() != null;
        boolean canNotify = getSystemService(NotificationManager.class).areNotificationsEnabled();
        boolean unclean = preferences.serviceRunning() && !connected;
        List<TimerHealth.Issue> issues = TimerHealth.evaluate(usageAccess, connected, canNotify, unclean);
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
                        + AndroidUpdates.status(this)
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
                .setMessage(prefix + AndroidUpdates.status(this))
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
                dialog.setMessage(prefix + AndroidUpdates.status(MainActivity.this) + "\n\n" + automatic);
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
                    .setNegativeButton("Close", null).show();
            return;
        }
        editFamilyPassphrase(null);
    }

    private void renameFamilyDevice(FamilyNetwork.Link link) {
        LinearLayout form = settingsForm();
        addText(form, "Device name (leave blank to use the default)", 16, INK, false);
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
            addText(form, "Family code (leave blank to create a family)", 16, INK, false);
            code.setSingleLine();
            form.addView(code);
        } else addText(form, "Use the same family passphrase on all linked devices.", 16, INK, false);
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
        TextView caption = addText(form, label, 16, INK, false);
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
        TextView count = addText(panel, "Looking for linked devices…", 15, MUTED, false);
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
                subtitle.setTextColor(device.status.active() ? TEAL : MUTED);
                return view;
            }

            // Every device can be stopped now, including idle or disabled
            // ones; only setting time needs a current turn.
            @Override public boolean isEnabled(int position) { return true; }
            @Override public boolean areAllItemsEnabled() { return true; }
        };
        list.setAdapter(rows);
        AlertDialog picker = new AlertDialog.Builder(this).setTitle("Choose a family device").setView(panel)
                .setNegativeButton("Close", null).show();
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
        if (!canEdit) addText(form, "No current turn to edit. You can still stop this device now.", 15, MUTED, false);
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
                .setMessage("It will sleep or lock in a few seconds. Its time remaining goes to zero, with no buffer, and a new turn can only start after a 30-minute break or when a parent starts one.")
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
            case "APPLIED": familyMessage(stopping
                    ? "Stopped. The device confirmed it is sleeping or locking now." : "Applied."); break;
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
        addText(form, "Total game and video time resets at midnight.", 15, MUTED, false);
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
        addText(form, "Disable for", 16, INK, true);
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
        CheckBox overlay = new CheckBox(this);
        overlay.setText("Show countdown over tracked apps");
        overlay.setChecked(preferences.overlay());
        form.addView(overlay);
        AlertDialog dialog = settingsDialog("Limits and countdown", form, "Save");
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
            preferences.save(first, bufferMinutes, overlay.isChecked(), watchLimit);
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

    private void showFreeLanguages() {
        new AlertDialog.Builder(this).setTitle("Free languages")
                .setMessage("Free languages are set on Windows, in Parent control panel \u2192 Free languages: "
                        + "start typing a language name or code there and choose a suggestion. That is "
                        + "where the Chrome extension can tell which language a video is in.\n\n"
                        + "On Android the timer only knows which app is in the foreground, not the language "
                        + "of a video inside it, so videos here always count.")
                .setPositiveButton("OK", null)
                .setOnDismissListener(dismissed -> { if (parentSession) showParentControls(); })
                .show();
    }

    private EditText minutesField(LinearLayout form, String label, int value) {
        TextView caption = addText(form, label, 16, INK, false);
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

    /** The usage log viewer, inside the credential-gated Parent controls. */
    private void showLogs() {
        TextView text = new TextView(this);
        text.setText(logViewText());
        text.setTextSize(13);
        text.setTypeface(Typeface.MONOSPACE);
        text.setTextIsSelectable(true);
        text.setContentDescription("Usage log entries, oldest first");
        text.setPadding(dp(16), dp(12), dp(16), dp(12));
        ScrollView scroll = new ScrollView(this);
        scroll.addView(text);
        AlertDialog dialog = new AlertDialog.Builder(this)
                .setTitle("Usage log")
                .setView(scroll)
                .setPositiveButton("Close", null)
                .setNeutralButton("Copy log", (window, which) -> {
                    try {
                        getSystemService(ClipboardManager.class).setPrimaryClip(
                                ClipData.newPlainText("Screen Session Timer usage log", text.getText()));
                    } catch (RuntimeException error) {
                        new AlertDialog.Builder(this).setMessage("The log could not be copied.")
                                .setPositiveButton("OK", null).show();
                    }
                })
                .setNegativeButton("Clear log", null)
                .setOnDismissListener(dismissed -> { if (parentSession) showParentControls(); })
                .create();
        dialog.show();
        // Newest entries are at the bottom; open scrolled to them.
        scroll.post(() -> scroll.fullScroll(View.FOCUS_DOWN));
        dialog.getButton(AlertDialog.BUTTON_NEGATIVE).setOnClickListener(view ->
                new AlertDialog.Builder(this)
                        .setMessage("Clear the whole usage log on this device?")
                        .setPositiveButton("Clear log", (window, which) -> {
                            UsageLog.clear(this);
                            UsageLog.append(this, "Parent cleared the usage log");
                            text.setText(logViewText());
                        })
                        .setNegativeButton("Cancel", null)
                        .show());
    }

    private String logViewText() {
        String entries = UsageLog.readAll(this);
        if (entries.isEmpty()) return "No log entries yet.";
        String shown = UsageLog.recent(entries, UsageLog.VIEW_CHARS);
        return shown.length() == entries.length() ? shown
                : "Showing the most recent entries. Older entries stay on this device.\n\n" + shown;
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
                .setPositiveButton("Save", (dialog, which) -> {
                    tracked.saveExtras(selected);
                    UsageLog.append(this, "Parent changed additional tracked apps (" + selected.size() + " chosen)");
                })
                .setNegativeButton("Cancel", null)
                .setOnDismissListener(dismissed -> { if (parentSession) showParentControls(); })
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
