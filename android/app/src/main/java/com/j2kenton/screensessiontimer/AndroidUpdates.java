package com.j2kenton.screensessiontimer;

import android.app.Activity;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.job.JobInfo;
import android.app.job.JobParameters;
import android.app.job.JobScheduler;
import android.app.job.JobService;
import android.content.BroadcastReceiver;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.content.pm.PackageManager;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.Arrays;
import java.util.Locale;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

public final class AndroidUpdates {
    private static final String REPOSITORY = "j2kenton/screen-session-timer";
    private static final String ASSET = "Screen-Session-Timer-Android.apk";
    private static final int PERIODIC = 5701, CHECK_NOW = 5702, NOTICE = 5703, MANUAL_CHECK = 5704;
    private static final String CHANNEL = "app_updates";
    private static final AtomicBoolean running = new AtomicBoolean();

    private AndroidUpdates() { }

    private static SharedPreferences settings(Context context) {
        return context.getSharedPreferences("app_updates", Context.MODE_PRIVATE);
    }

    static boolean enabled(Context context) { return settings(context).getBoolean("enabled", false); }

    static String status(Context context) {
        return settings(context).getString("status", "No check has run yet.");
    }

    private static void status(Context context, String status) { settings(context).edit().putString("status", status).apply(); }

    /**
     * Records an update-check outcome where a parent can actually find it:
     * the status shown in Parent controls (with when it happened) and the
     * usage log. Before this, a check that found nothing newer, waited, or
     * failed was indistinguishable from a check that never ran.
     */
    private static void record(Context context, String status) {
        settings(context).edit().putString("status", status)
                .putLong("last_check_at", System.currentTimeMillis()).apply();
        UsageLog.append(context, "Update check: " + status);
    }

    static String installedVersion(Context context) {
        try {
            PackageInfo info = context.getPackageManager().getPackageInfo(context.getPackageName(), 0);
            return info.versionName + " (version code " + info.getLongVersionCode() + ")";
        } catch (PackageManager.NameNotFoundException missing) {
            return "unknown";
        }
    }

    /** Installed version and the last check outcome, for Parent controls. */
    static String summary(Context context) {
        long at = settings(context).getLong("last_check_at", 0);
        String when = at == 0 ? "never"
                : android.text.format.DateUtils.formatDateTime(context, at,
                        android.text.format.DateUtils.FORMAT_SHOW_DATE
                                | android.text.format.DateUtils.FORMAT_SHOW_TIME);
        return "Installed version: " + installedVersion(context)
                + "\nLast check: " + when + " — " + status(context);
    }

    static void setEnabled(Context context, boolean enabled) {
        settings(context).edit().putBoolean("enabled", enabled).apply();
        if (enabled) { schedule(context, true); return; }
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        scheduler.cancel(PERIODIC);
        scheduler.cancel(CHECK_NOW);
        // A one-off check a parent asked for is not automatic updating:
        // turning automatic updates off must not cancel it or its approval.
        if (!manualPending(context)) {
            clearApproval(context);
            status(context, "Automatic updates are off.");
        } else if (pendingApproval(context) == null) {
            // The check a parent asked for may have been riding on the
            // automatic job just cancelled; give it its own job.
            scheduleManual(context);
        }
    }

    /** A parent asked for a one-off check; it runs whether or not automatic updates are on. */
    static boolean manualPending(Context context) {
        return settings(context).getBoolean("manual_check", false);
    }

    private static void setManualPending(Context context, boolean pending) {
        settings(context).edit().putBoolean("manual_check", pending).apply();
    }

    enum CheckResult { STARTED, ALREADY_CHECKING, APPROVAL_PENDING, INSTALLS_NOT_ALLOWED }

    /**
     * Starts a single update check now, from Parent controls. Reuses the
     * automatic flow (same download, checksum, signature and between-turns
     * rules) without turning automatic updates on.
     */
    static CheckResult checkNow(Context context) {
        if (pendingApproval(context) != null) return CheckResult.APPROVAL_PENDING;
        if (!context.getPackageManager().canRequestPackageInstalls())
            return CheckResult.INSTALLS_NOT_ALLOWED;
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        setManualPending(context, true);
        if (scheduler.getPendingJob(CHECK_NOW) != null || scheduler.getPendingJob(MANUAL_CHECK) != null)
            return CheckResult.ALREADY_CHECKING;
        status(context, "Waiting to check for an update.");
        scheduleManual(context);
        return CheckResult.STARTED;
    }

    private static void scheduleManual(Context context) {
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        if (scheduler.getPendingJob(MANUAL_CHECK) != null) return;
        scheduler.schedule(new JobInfo.Builder(MANUAL_CHECK, new ComponentName(context, Check.class))
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY).setPersisted(true)
                .setBackoffCriteria(TimeUnit.MINUTES.toMillis(5), JobInfo.BACKOFF_POLICY_LINEAR).build());
    }

    static void schedule(Context context, boolean now) {
        if (!enabled(context)) return;
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        ComponentName service = new ComponentName(context, Check.class);
        if (scheduler.getPendingJob(PERIODIC) == null) {
            scheduler.schedule(new JobInfo.Builder(PERIODIC, service).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                    .setPeriodic(TimeUnit.HOURS.toMillis(6)).setPersisted(true).build());
        }
        if (now && scheduler.getPendingJob(CHECK_NOW) == null) {
            status(context, "Waiting to check for an update.");
            scheduler.schedule(new JobInfo.Builder(CHECK_NOW, service).setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                    .setBackoffCriteria(TimeUnit.MINUTES.toMillis(5), JobInfo.BACKOFF_POLICY_LINEAR).build());
        }
    }

    private static Intent approvalIntent(Context context) {
        return new Intent(context, Approval.class).setAction("com.j2kenton.screensessiontimer.APP_UPDATE_APPROVAL");
    }

    static PendingIntent pendingApproval(Context context) {
        return PendingIntent.getActivity(context, NOTICE, approvalIntent(context),
                PendingIntent.FLAG_NO_CREATE | PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_ONE_SHOT);
    }

    private static void clearApproval(Context context) {
        PendingIntent pending = pendingApproval(context);
        if (pending != null) pending.cancel();
        context.getSystemService(NotificationManager.class).cancel(NOTICE);
    }

    private static boolean availableBetweenTurns() {
        TimerService service = TimerService.connected();
        return service == null || !service.isArmed();
    }

    public static final class Check extends JobService {
        private final Handler handler = new Handler(Looper.getMainLooper());
        private JobParameters current;

        @Override public boolean onStartJob(JobParameters params) {
            boolean manual = params.getJobId() == MANUAL_CHECK;
            if ((!enabled(this) && !manual) || pendingApproval(this) != null) {
                if (manual) setManualPending(this, false);
                return false;
            }
            if (!getPackageManager().canRequestPackageInstalls()) {
                record(this, "Allow installs from Screen Session Timer, then check again.");
                if (manual) setManualPending(this, false);
                return false;
            }
            if (!availableBetweenTurns()) {
                // The job retries with backoff for as long as the turn lasts;
                // log the wait once, not on every retry.
                String waiting = "Waiting for the current turn to end before checking for an update.";
                if (waiting.equals(status(this))) status(this, waiting); else record(this, waiting);
                handler.post(() -> jobFinished(params, true));
                return true;
            }
            if (!running.compareAndSet(false, true)) return false;
            current = params;
            record(this, "Checking for an update (installed " + installedVersion(this) + ").");
            new Thread(() -> {
                File apk = new File(getCacheDir(), "screen-session-timer-update.apk");
                try {
                    int session = prepareUpdate(this, apk);
                    handler.post(() -> finishCheck(params, session));
                } catch (Exception error) {
                    Log.w("ScreenSessionTimer", "Automatic update check failed", error);
                    record(this, "Update check failed (" + failureKind(error) + "). Check again later.");
                    handler.post(() -> finishCheck(params, -1));
                } finally { apk.delete(); }
            }, "app-update-check").start();
            return true;
        }

        private void finishCheck(JobParameters params, int sessionId) {
            running.set(false);
            boolean activeJob = current == params;
            if (activeJob) current = null;
            boolean allowed = enabled(this) || params.getJobId() == MANUAL_CHECK || manualPending(this);
            boolean retry = activeJob && allowed && !availableBetweenTurns();
            if (sessionId < 0 && !retry) setManualPending(this, false);
            if (sessionId >= 0) {
                PackageInstaller installer = getPackageManager().getPackageInstaller();
                if (!activeJob || !allowed || retry) {
                    discard(installer, sessionId);
                    if (!retry) setManualPending(this, false);
                } else {
                    try (PackageInstaller.Session session = installer.openSession(sessionId)) {
                        Intent result = new Intent(this, Result.class).setAction("com.j2kenton.screensessiontimer.APP_UPDATE_RESULT");
                        PendingIntent callback = PendingIntent.getBroadcast(this, sessionId, result,
                                PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0));
                        record(this, "Installing the update.");
                        session.commit(callback.getIntentSender());
                    } catch (IOException | RuntimeException failure) {
                        record(this, "Update check failed (the Android installer could not start).");
                        setManualPending(this, false);
                        Log.w("ScreenSessionTimer", "Automatic installation failed", failure);
                        discard(installer, sessionId);
                    }
                }
            }
            if (activeJob) jobFinished(params, retry);
        }

        @Override public boolean onStopJob(JobParameters params) {
            if (current == params) current = null;
            return enabled(this) || params.getJobId() == MANUAL_CHECK;
        }
    }

    private static int prepareUpdate(Context context, File apk) throws Exception {
        JSONObject release;
        try (InputStream input = open("https://api.github.com/repos/" + REPOSITORY + "/releases/latest")) {
            ByteArrayOutputStream json = new ByteArrayOutputStream();
            copy(input, json, 1024 * 1024);
            release = new JSONObject(new String(json.toByteArray(), StandardCharsets.UTF_8));
        }
        JSONArray assets = release.getJSONArray("assets");
        JSONObject asset = null;
        for (int index = 0; index < assets.length(); index++) {
            JSONObject entry = assets.getJSONObject(index);
            if (ASSET.equals(entry.optString("name"))) { asset = entry; break; }
        }
        if (asset == null) { record(context, "The latest release has no Android package."); return -1; }
        String tag = release.getString("tag_name");
        String url = "https://github.com/" + REPOSITORY + "/releases/download/" + tag + "/" + ASSET;
        String expected = asset.optString("digest");
        if (!tag.matches("v[0-9]+\\.[0-9]+\\.[0-9]+") || !url.equals(asset.optString("browser_download_url"))
                || !expected.matches("sha256:[a-fA-F0-9]{64}")) throw new IOException("Invalid release metadata");
        if (expected.equals(settings(context).getString("current_asset", ""))) {
            record(context, "Up to date: installed " + installedVersion(context)
                    + ", latest release " + tag + ".");
            return -1;
        }

        MessageDigest digest = MessageDigest.getInstance("SHA-256");
        try (InputStream input = new java.security.DigestInputStream(open(url), digest);
             OutputStream output = new FileOutputStream(apk)) {
            copy(input, output, 20 * 1024 * 1024);
        }
        StringBuilder actual = new StringBuilder("sha256:");
        for (byte part : digest.digest()) actual.append(String.format(Locale.ROOT, "%02x", part & 0xff));
        if (!expected.equalsIgnoreCase(actual.toString())) throw new IOException("Package checksum mismatch");

        PackageManager manager = context.getPackageManager();
        PackageInfo current = manager.getPackageInfo(context.getPackageName(), PackageManager.GET_SIGNING_CERTIFICATES);
        PackageInfo candidate = manager.getPackageArchiveInfo(apk.getAbsolutePath(), PackageManager.GET_SIGNING_CERTIFICATES);
        if (candidate == null || !current.packageName.equals(candidate.packageName) || candidate.signingInfo == null
                || !Arrays.equals(current.signingInfo.getApkContentsSigners(), candidate.signingInfo.getApkContentsSigners()))
            throw new IOException("The update's package or signature did not match");
        if (candidate.getLongVersionCode() <= current.getLongVersionCode()) {
            settings(context).edit().putString("current_asset", expected).apply();
            record(context, "Up to date: installed " + installedVersion(context)
                    + ", latest release " + tag + " is not newer.");
            return -1;
        }

        PackageInstaller installer = manager.getPackageInstaller();
        PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        params.setAppPackageName(current.packageName);
        params.setSize(apk.length());
        if (Build.VERSION.SDK_INT >= 31) params.setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED);
        int sessionId = installer.createSession(params);
        try (PackageInstaller.Session session = installer.openSession(sessionId);
             InputStream input = new FileInputStream(apk); OutputStream output = session.openWrite("base.apk", 0, apk.length())) {
            copy(input, output, apk.length());
            session.fsync(output);
        } catch (IOException | RuntimeException failure) {
            discard(installer, sessionId);
            throw failure;
        }
        // Remember what is being installed, so the next check knows this release
        // is already on the device instead of downloading it again.
        record(context, "Update downloaded (" + candidate.versionName
                + ", version code " + candidate.getLongVersionCode() + ").");
        settings(context).edit().putString("pending_asset", expected)
                .putLong("pending_version", candidate.getLongVersionCode()).apply();
        return sessionId;
    }

    // Called once the new package is in place: if the installed version is the one
    // we prepared, mark its release as current.
    static void recordInstalled(Context context) {
        SharedPreferences preferences = settings(context);
        String pending = preferences.getString("pending_asset", "");
        long version = preferences.getLong("pending_version", -1);
        if (pending.isEmpty()) return;
        try {
            long installed = context.getPackageManager().getPackageInfo(context.getPackageName(), 0).getLongVersionCode();
            SharedPreferences.Editor edit = preferences.edit().remove("pending_asset").remove("pending_version");
            if (installed == version) { edit.putString("current_asset", pending); UsageLog.append(context, "Update installed (version code " + installed + ")"); }
            edit.apply();
        } catch (PackageManager.NameNotFoundException ignored) { }
    }

    private static String failureKind(Exception error) {
        String message = error.getMessage();
        if (message != null && !message.isEmpty()) return message;
        return error.getClass().getSimpleName();
    }

    private static void discard(PackageInstaller installer, int sessionId) {
        try { installer.abandonSession(sessionId); }
        catch (RuntimeException failure) { Log.w("ScreenSessionTimer", "Could not discard update session", failure); }
    }

    private static InputStream open(String address) throws IOException {
        javax.net.ssl.HttpsURLConnection connection = (javax.net.ssl.HttpsURLConnection)new URL(address).openConnection();
        connection.setConnectTimeout(15000);
        connection.setReadTimeout(20000);
        connection.setRequestProperty("User-Agent", "ScreenSessionTimer");
        return connection.getInputStream();
    }

    private static void copy(InputStream input, OutputStream output, long maximum) throws IOException {
        byte[] buffer = new byte[16384];
        long total = 0;
        for (int read; (read = input.read(buffer)) != -1;) {
            total += read;
            if (total > maximum) throw new IOException("Update package exceeds its download limit");
            output.write(buffer, 0, read);
        }
    }

    public static final class Result extends BroadcastReceiver {
        @Override public void onReceive(Context context, Intent intent) {
            if (Intent.ACTION_MY_PACKAGE_REPLACED.equals(intent.getAction())) {
                recordInstalled(context);
                schedule(context, false);
                return;
            }
            int result = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
            if (result == PackageInstaller.STATUS_PENDING_USER_ACTION && (enabled(context) || manualPending(context))) {
                Intent systemApproval = intent.getParcelableExtra(Intent.EXTRA_INTENT);
                if (systemApproval == null) return;
                PendingIntent approval = PendingIntent.getActivity(context, NOTICE,
                        approvalIntent(context).putExtra(Intent.EXTRA_INTENT, systemApproval),
                        PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_ONE_SHOT);
                record(context, "Update downloaded; Android needs you to approve the install.");
                NotificationManager manager = context.getSystemService(NotificationManager.class);
                manager.createNotificationChannel(new NotificationChannel(CHANNEL, "App updates", NotificationManager.IMPORTANCE_DEFAULT));
                if (manager.areNotificationsEnabled()) {
                    manager.notify(NOTICE, new Notification.Builder(context, CHANNEL).setSmallIcon(R.drawable.ic_timer)
                            .setContentTitle("Screen Session Timer update").setContentText("Tap to approve the install.")
                            .setContentIntent(approval).setAutoCancel(true).build());
                }
            } else {
                if (result == PackageInstaller.STATUS_SUCCESS) recordInstalled(context);
                clearApproval(context);
                if (enabled(context) || manualPending(context)) record(context,
                        result == PackageInstaller.STATUS_SUCCESS
                                ? "Update installed (" + installedVersion(context) + ")."
                                : "The update was not installed. You can check again from Parent controls.");
                setManualPending(context, false);
            }
        }
    }

    public static final class Approval extends Activity {
        @Override protected void onCreate(android.os.Bundle state) {
            super.onCreate(state);
            Intent approval = getIntent().getParcelableExtra(Intent.EXTRA_INTENT);
            if ((enabled(this) || manualPending(this)) && approval != null) startActivity(approval);
            finish();
        }
    }
}
