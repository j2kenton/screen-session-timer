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
import android.os.PowerManager;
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
    private Button usageAccess;
    private Button setup;
    private Button restrictedSettings;
    private Button notifications;
    private Button parentControls;
    private TextView parentLockNotice;
    private Button finishUpdate;
    private boolean awaitingInstallSettings;
    // True while Parent controls is open: the screen lock is confirmed once,
    // when it opens, and not again until it is closed.
    private boolean parentSession;
    // The landing (Today) or section dialog currently showing, and the section
    // a child dialog should return to: "Today" for the landing, else a section
    // name. A dialog named here was dismissed to open the next one, so its
    // dismiss listener must not navigate again.
    private AlertDialog parentDialog;
    private AlertDialog suppressedParentDialog;
    private AlertDialog suppressedReturnDialog;
    private String currentParentSection;
    private TextView parentCountdown;
    private TextView parentStatus;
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

        // Speak reminders lives in Parent controls -> Warnings & display. The
        // setup buttons stay here so first-time setup works before a parent
        // screen lock exists; Setup & health mirrors their status.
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
        usageAccess.setVisibility(hasUsageAccess ? View.GONE : View.VISIBLE);
        setup.setVisibility(connected ? View.GONE : View.VISIBLE);
        restrictedSettings.setVisibility(connected ? View.GONE : View.VISIBLE);
        notifications.setVisibility(canNotify ? View.GONE : View.VISIBLE);
        long until = preferences.disabledUntil();
        if (TimerPreferences.isDisabled(until, System.currentTimeMillis())) {
            setText(countdown, "Disabled");
            setText(status, until == TimerPreferences.UNTIL_ENABLED ? "Until you turn it back on"
                    : "Until " + DateUtils.formatDateTime(this, until, DateUtils.FORMAT_SHOW_DATE | DateUtils.FORMAT_SHOW_TIME));
            updateParentStatus();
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
        updateParentStatus();
    }

    // The Today landing mirrors the main countdown and status while it shows.
    private void updateParentStatus() {
        if (parentCountdown != null) setText(parentCountdown, countdown.getText().toString());
        if (parentStatus != null) setText(parentStatus, status.getText().toString());
    }

    private boolean startSession(boolean test) {
        TimerService service = TimerService.connected();
        if (service == null || !ForegroundApp.hasAccess(this)) {
            new AlertDialog.Builder(this).setMessage("Finish enabling app detection and screen lock first.")
                    .setPositiveButton("OK", null)
                    .setOnDismissListener(dialog -> returnToParentControls()).show();
            return false;
        }
        service.arm(test);
        render();
        return true;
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
        if (resultCode == RESULT_OK) { parentSession = true; showParentControls(); }
        else if (this instanceof OverlayControls) finish();
    }

    /**
     * Parent controls opens on Today: status and quick actions, then the
     * section list (Limits, What counts, Warnings &amp; display, Family,
     * Setup &amp; health, Admin) in the same order as Windows. Each section is
     * a sub-screen; Back from a section returns here, and Back or a tap
     * outside here closes Parent controls, as leaving the old menu did.
     * Every existing control appears in exactly one section; the setup and
     * update-approval buttons stay on the main screen (see onCreate), with
     * their status mirrored in Setup &amp; health and Admin.
     */
    private void showParentControls() {
        // Defence in depth: never show the panel if the lock was removed meanwhile.
        if (!getSystemService(KeyguardManager.class).isDeviceSecure()) {
            requireScreenLock();
            return;
        }
        if (isFinishing() || isDestroyed()) return;
        currentParentSection = "Today";
        LinearLayout form = parentForm();
        addNote(form, "Device screen lock confirmed. It will not be asked again until you close Parent controls.");
        sectionHeading(form, "Today");
        parentCountdown = addText(form, countdown.getText().toString(), 40, TEAL, true);
        parentStatus = addText(form, status.getText().toString(), 16, INK, false);
        parentStatus.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        TextView todayCountdown = parentCountdown;
        TextView todayStatus = parentStatus;

        sectionHeading(form, "Quick actions");
        TimerService service = TimerService.connected();
        boolean armed = service != null && service.isArmed();
        boolean disabled = TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis());
        if (armed && !disabled) parentItem(form, "Set time remaining", () -> editRemaining(service));
        if (!disabled && preferences.watchLimit())
            parentItem(form, "Start new turn", () -> { if (startSession(false)) showParentControls(); });
        if (armed && !disabled) parentItem(form, "End turn now", () -> {
            TimerService connected = TimerService.connected();
            if (connected != null) connected.stop();
            render();
            showParentControls();
        });
        if (disabled) parentItem(form, "Enable timer now", () -> {
            if (requireScreenLock()) { setTrackingDisabledUntil(0); showParentControls(); }
        });
        else parentItem(form, "Disable timer", () -> { if (requireScreenLock()) editTrackingDisable(); });

        sectionHeading(form, "Sections");
        addNote(form, "Today — current section");
        sectionItem(form, "Limits", (preferences.watchLimit()
                ? "Session " + preferences.soft() + " + " + preferences.sessionBuffer() + " buffer" : "Session off")
                + " · Daily " + (preferences.dailyEnabled() ? "on" : "off")
                + " · Bedtime " + (preferences.bedtime().enabled ? "on" : "off"));
        sectionItem(form, "What counts", "Tracked apps · Free languages");
        sectionItem(form, "Warnings & display", "Speak reminders · Show countdown");
        sectionItem(form, "Family", FamilyNetwork.Link.load(this) != null
                ? "Linked devices · Set time remaining on another device" : "Link family devices");
        sectionItem(form, "Setup & health", "Permissions · Screen lock · Battery");
        sectionItem(form, "Admin", "Automatic updates · One-minute test · Close parent controls");
        addNote(form, this instanceof OverlayControls
                ? "Back closes Parent controls and returns to the game or video."
                : "Back or a tap outside closes Parent controls.");

        AlertDialog.Builder panel = new AlertDialog.Builder(this).setTitle("Parent controls")
                .setView(scrolled(form));
        if (this instanceof OverlayControls)
            panel.setNegativeButton("Back to game or video", (dialog, which) -> closeParentControls());
        AlertDialog dialog = panel.show();
        parentDialog = dialog;
        markHeading(dialog);
        dialog.setOnDismissListener(dismissed -> {
            if (parentDialog == dialog) parentDialog = null;
            if (parentCountdown == todayCountdown) parentCountdown = null;
            if (parentStatus == todayStatus) parentStatus = null;
            if (suppressedParentDialog == dialog) { suppressedParentDialog = null; return; }
            // Back or a tap outside on the landing closes Parent controls.
            if (parentSession && !isFinishing() && !isDestroyed()) closeParentControls();
        });
    }

    private void showParentSection(String section) {
        if (!getSystemService(KeyguardManager.class).isDeviceSecure()) {
            requireScreenLock();
            return;
        }
        if (isFinishing() || isDestroyed()) return;
        currentParentSection = section;
        LinearLayout form = parentForm();
        switch (section) {
            case "Limits":
                parentItem(form, "Session limit", this::editDefaults);
                parentItem(form, "Daily limit", this::editDailyLimit);
                parentItem(form, "Bedtime schedule", this::editBedtime);
                addNote(form, "A five-minute break away from tracked apps resets the session. The break length is fixed.");
                break;
            case "What counts":
                parentItem(form, "Choose additional apps", this::chooseApps);
                parentItem(form, "Free languages", this::showFreeLanguages);
                break;
            case "Warnings & display": {
                Switch voice = new Switch(this);
                voice.setText("Speak reminders");
                voice.setMinHeight(dp(48));
                voice.setChecked(preferences.spoken());
                voice.setOnCheckedChangeListener((control, enabled) -> {
                    preferences.setSpoken(enabled);
                    TimerService connected = TimerService.connected();
                    if (connected != null) connected.settingsChanged();
                });
                add(form, voice, 8);
                Switch overlay = new Switch(this);
                overlay.setText("Show countdown over tracked apps");
                overlay.setMinHeight(dp(48));
                overlay.setChecked(preferences.overlay());
                overlay.setOnCheckedChangeListener((control, enabled) -> {
                    // The overlay flag is saved with the session limits, so
                    // pass the current limits through unchanged.
                    preferences.save(preferences.soft(), preferences.sessionBuffer(), enabled, preferences.watchLimit());
                    TimerService connected = TimerService.connected();
                    if (connected != null) connected.settingsChanged();
                    render();
                });
                add(form, overlay, 8);
                break;
            }
            case "Family":
                parentItem(form, "Family network", () -> { if (requireScreenLock()) editFamily(); });
                if (FamilyNetwork.Link.load(this) != null)
                    parentItem(form, "Set time remaining on another device",
                            () -> { if (requireScreenLock()) findFamilyDevices(); });
                break;
            case "Setup & health":
                addSetupStatus(form);
                break;
            case "Admin":
                parentItem(form, "Automatic updates", () -> { if (requireScreenLock()) editAutomaticUpdates(); });
                if (AndroidUpdates.pendingApproval(this) != null)
                    addNote(form, "An app update is waiting for approval. Use Approve app update on the main screen.");
                boolean disabled = TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis());
                if (!disabled && preferences.watchLimit())
                    parentItem(form, "Run one-minute test",
                            () -> { if (startSession(true)) showParentSection("Admin"); });
                parentItem(form, "Close parent controls", this::closeParentControls);
                break;
            default:
                break;
        }
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle(section).setView(scrolled(form))
                .setNegativeButton("Back", (window, which) -> replaceParentDialog(this::showParentControls))
                .show();
        parentDialog = dialog;
        markHeading(dialog);
        dialog.setOnDismissListener(dismissed -> {
            if (parentDialog == dialog) parentDialog = null;
            if (suppressedParentDialog == dialog) { suppressedParentDialog = null; return; }
            // Back or a tap outside on a section returns to the section list.
            if (parentSession && !isFinishing() && !isDestroyed()) showParentControls();
        });
    }

    // Status only: the buttons that fix these stay on the main screen, where
    // first-time setup can reach them without a parent screen lock.
    private void addSetupStatus(LinearLayout form) {
        boolean usage = ForegroundApp.hasAccess(this);
        addNote(form, usage ? "Usage access: Allowed"
                : "Usage access: Not allowed — use Allow usage access on the main screen.");
        boolean connected = TimerService.connected() != null;
        addNote(form, connected ? "Screen-lock service: On"
                : "Screen-lock service: Off — use Enable screen lock on the main screen. "
                        + "If Android blocks it, use App info for restricted settings there first.");
        boolean notifications = getSystemService(NotificationManager.class).areNotificationsEnabled();
        addNote(form, notifications ? "Timer notifications: Allowed"
                : "Timer notifications: Not allowed — use Allow timer notifications on the main screen.");
        addNote(form, "Device screen lock: Set. Parent controls use it, so it must be a PIN, pattern "
                + "or password only a parent knows.");
        boolean automaticTime = Settings.Global.getInt(getContentResolver(), Settings.Global.AUTO_TIME, 0) != 0;
        addNote(form, "Automatic date and time: " + (automaticTime ? "On" : "Off")
                + ". Bedtime and the daily reset follow the device clock, so leave automatic date and time turned on.");
        PowerManager power = getSystemService(PowerManager.class);
        boolean unrestricted = power != null && power.isIgnoringBatteryOptimizations(getPackageName());
        addNote(form, unrestricted ? "Battery optimisation: Not restricted for this app."
                : "Battery optimisation: Restricted — if the countdown stops in the background, "
                        + "allow Screen Session Timer in Android battery settings.");
        addNote(form, "If a permission above is turned off, the timer may not detect tracked apps or lock "
                + "the screen. The main screen shows the setup button again.");
    }

    private LinearLayout parentForm() {
        LinearLayout form = settingsForm();
        form.setPadding(dp(24), dp(8), dp(24), dp(16));
        return form;
    }

    private ScrollView scrolled(LinearLayout form) {
        ScrollView scroll = new ScrollView(this);
        scroll.addView(form);
        return scroll;
    }

    private void sectionHeading(LinearLayout form, String text) {
        TextView heading = addText(form, text, 20, INK, true);
        heading.setAccessibilityHeading(true);
        heading.setPadding(0, dp(12), 0, 0);
    }

    private void addNote(LinearLayout form, String text) {
        addText(form, text, 15, MUTED, false);
    }

    // A control inside Parent controls: the landing or section dialog closes
    // first, and the child dialog returns to it when it is dismissed.
    private void parentItem(LinearLayout form, String label, Runnable action) {
        button(form, label, 8, view -> replaceParentDialog(action));
    }

    private void sectionItem(LinearLayout form, String section, String summary) {
        Button item = button(form, section + "\n" + summary, 8,
                view -> replaceParentDialog(() -> showParentSection(section)));
        item.setGravity(Gravity.START | Gravity.CENTER_VERTICAL);
        item.setPaddingRelative(dp(16), dp(8), dp(16), dp(8));
    }

    private void replaceParentDialog(Runnable next) {
        if (parentDialog != null) {
            suppressedParentDialog = parentDialog;
            parentDialog.dismiss();
        }
        next.run();
    }

    private void returnToParentControls() {
        if (!parentSession || isFinishing() || isDestroyed()) return;
        if (currentParentSection == null || currentParentSection.equals("Today")) showParentControls();
        else showParentSection(currentParentSection);
    }

    private void closeParentControls() {
        parentSession = false;
        currentParentSection = null;
        parentCountdown = null;
        parentStatus = null;
        if (this instanceof OverlayControls) finish();
    }

    private void markHeading(AlertDialog dialog) {
        if (dialog.getWindow() == null) return;
        View title = dialog.getWindow().findViewById(android.R.id.title);
        if (title instanceof TextView) title.setAccessibilityHeading(true);
    }

    private void editAutomaticUpdates() {
        boolean enabled = AndroidUpdates.enabled(this);
        boolean installsAllowed = getPackageManager().canRequestPackageInstalls();
        AlertDialog.Builder dialog = new AlertDialog.Builder(this).setTitle("Automatic updates")
                .setMessage((enabled ? AndroidUpdates.status(this) : "Check GitHub for new versions and install when Android allows it.")
                        + (enabled && !installsAllowed ? "\n\nAllow installs from this app to continue." : ""))
                .setPositiveButton(enabled ? "Turn off" : "Turn on", (window, which) -> {
                    AndroidUpdates.setEnabled(this, !enabled);
                    if (!enabled && !installsAllowed) openUpdateInstallSettings();
                    render();
                }).setNegativeButton("Close", null);
        if (enabled) dialog.setNeutralButton(installsAllowed ? "Check now" : "Allow installs", (window, which) -> {
            if (installsAllowed) AndroidUpdates.schedule(this, true);
            else openUpdateInstallSettings();
        });
        dialog.show().setOnDismissListener(dismissed -> returnToParentControls());
    }

    private void openUpdateInstallSettings() {
        awaitingInstallSettings = true;
        startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + getPackageName())));
    }

    private void editFamily() {
        FamilyNetwork.Link link = FamilyNetwork.Link.load(this);
        if (link != null) {
            String[] actions = {"Rename this device", "Copy family code", "Update passphrase on this device", "Leave family"};
            AlertDialog dialog = new AlertDialog.Builder(this).setTitle(link.displayName())
                    .setItems(actions, (window, which) -> {
                        if (which == 0) { suppressedReturnDialog = (AlertDialog) window; renameFamilyDevice(link); }
                        else if (which == 1) getSystemService(ClipboardManager.class)
                                .setPrimaryClip(ClipData.newPlainText("Screen Session Timer family code", link.code()));
                        else if (which == 2) { suppressedReturnDialog = (AlertDialog) window; editFamilyPassphrase(link); }
                        else if (FamilyNetwork.Link.remove(this)) refreshFamilyService();
                        else {
                            suppressedReturnDialog = (AlertDialog) window;
                            familyMessage("The family link could not be removed.", true);
                        }
                    })
                    .setNegativeButton("Close", null).show();
            dialog.setOnDismissListener(dismissed -> {
                if (suppressedReturnDialog == dialog) { suppressedReturnDialog = null; return; }
                returnToParentControls();
            });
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
                refreshFamilyService();
                suppressedReturnDialog = dialog;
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
        refreshFamilyService();
        suppressedReturnDialog = dialog;
        dialog.dismiss();
        if (updated) familyMessage("The family passphrase on this device was updated.", true);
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

            @Override public boolean isEnabled(int position) { return getItem(position).status.canEdit(); }
            @Override public boolean areAllItemsEnabled() { return false; }
        };
        list.setAdapter(rows);
        AlertDialog picker = new AlertDialog.Builder(this).setTitle("Choose a family device").setView(panel)
                .setNegativeButton("Close", null).show();
        list.setOnItemClickListener((parent, view, position, id) -> {
            FamilyNetwork.Device device = rows.getItem(position);
            if (!device.status.canEdit()) return;
            suppressedReturnDialog = picker;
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
        picker.setOnDismissListener(dialog -> {
            handler.removeCallbacks(scan);
            if (suppressedReturnDialog == picker) { suppressedReturnDialog = null; return; }
            returnToParentControls();
        });
        handler.post(scan);
    }

    private void editFamilyRemaining(FamilyNetwork.Link link, FamilyNetwork.Device device) {
        LinearLayout form = settingsForm();
        EditText minutes = minutesField(form, "Minutes left in the current turn", 15);
        AlertDialog dialog = settingsDialog(device.name, form, "Apply");
        Button apply = dialog.getButton(AlertDialog.BUTTON_POSITIVE);
        apply.setOnClickListener(view -> {
            int amount = readMinutes(minutes, 0);
            if (amount < 0) return;
            apply.setEnabled(false);
            new Thread(() -> {
                String response;
                try { response = FamilyNetwork.set(link, device, amount); }
                catch (Exception unavailable) { response = "UNAVAILABLE"; }
                String reply = response;
                runOnUiThread(() -> {
                    if (!dialog.isShowing() || isFinishing()) return;
                    if (reply.equals("APPLIED")) { suppressedReturnDialog = dialog; dialog.dismiss(); }
                    else apply.setEnabled(true);
                    switch (reply) {
                        case "APPLIED": familyMessage("Applied.", true); break;
                        case "NO_TURN": familyMessage("This device has no current turn to edit."); break;
                        case "DENIED": familyMessage("The saved family credentials differ. Set the same passphrase on both devices in Family network."); break;
                        case "WAIT": familyMessage("Too many attempts. Try again shortly."); break;
                        default: familyMessage("Device unavailable. No confirmation received."); break;
                    }
                });
            }, "family-set").start();
        });
    }

    private void familyMessage(String message) {
        familyMessage(message, false);
    }

    // returnAfter is for terminal messages; the rest sit over a dialog that
    // is still open, which returns to its section itself when dismissed.
    private void familyMessage(String message, boolean returnAfter) {
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle("Family network")
                .setMessage(message).setPositiveButton("OK", null).show();
        if (returnAfter) dialog.setOnDismissListener(dismissed -> returnToParentControls());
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
        ScrollView scroll = new ScrollView(this);
        scroll.addView(form);
        AlertDialog dialog = new AlertDialog.Builder(this).setTitle(title).setView(scroll)
                .setPositiveButton(positive, null).setNegativeButton("Cancel", null).show();
        // Back to the section it came from afterwards, without confirming the
        // screen lock again. A dialog that chains into the next one (the
        // family dialogs) names itself in suppressedReturnDialog first.
        dialog.setOnDismissListener(dismissed -> {
            if (suppressedReturnDialog == dialog) { suppressedReturnDialog = null; return; }
            returnToParentControls();
        });
        return dialog;
    }

    private void showFreeLanguages() {
        new AlertDialog.Builder(this).setTitle("Free languages")
                .setMessage("Free languages are set on Windows, in Parent control panel \u2192 What counts \u2192 Free languages, "
                        + "where the Chrome extension can tell which language a video is in.\n\n"
                        + "On Android the timer only knows which app is in the foreground, not the language "
                        + "of a video inside it, so videos here always count.")
                .setPositiveButton("OK", null)
                .setOnDismissListener(dismissed -> returnToParentControls())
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
                .setOnDismissListener(dismissed -> returnToParentControls())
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
