package com.j2kenton.screensessiontimer;

import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.content.pm.ResolveInfo;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

final class TrackedApps {
    private static final Set<String> ALWAYS_TRACKED = new HashSet<>(Arrays.asList(
            "com.roblox.client", "com.google.android.youtube", "com.google.android.apps.youtube.kids",
            "com.netflix.mediaclient", "com.disney.disneyplus"));

    private final Context context;
    private final PackageManager packages;
    private final SharedPreferences preferences;

    TrackedApps(Context context) {
        this.context = context;
        packages = context.getPackageManager();
        preferences = context.getSharedPreferences("tracking", Context.MODE_PRIVATE);
    }

    boolean contains(String app) {
        if (app == null || app.equals(context.getPackageName())) return false;
        if (ALWAYS_TRACKED.contains(app) || extras().contains(app)) return true;
        try {
            return isGame(packages.getApplicationInfo(app, 0));
        } catch (PackageManager.NameNotFoundException ignored) {
            return false;
        }
    }

    Set<String> extras() {
        return preferences.getStringSet("extra_apps", Collections.emptySet());
    }

    void saveExtras(Set<String> extras) {
        preferences.edit().putStringSet("extra_apps", new HashSet<>(extras)).apply();
    }

    /** Installed apps that count without being ticked: known video apps and games. */
    List<ApplicationInfo> automaticApps() {
        return launcherApps(true);
    }

    /** Every other installed app; it counts only if a parent ticks it. */
    List<ApplicationInfo> selectableApps() {
        return launcherApps(false);
    }

    private List<ApplicationInfo> launcherApps(boolean automatic) {
        Intent launcher = new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER);
        List<ApplicationInfo> options = new ArrayList<>();
        Set<String> seen = new HashSet<>();
        for (ResolveInfo result : packages.queryIntentActivities(launcher, 0)) {
            ApplicationInfo app = result.activityInfo.applicationInfo;
            if (app.packageName.equals(context.getPackageName())
                    || (ALWAYS_TRACKED.contains(app.packageName) || isGame(app)) != automatic
                    || !seen.add(app.packageName)) continue;
            options.add(app);
        }
        options.sort(Comparator.comparing(this::label, String.CASE_INSENSITIVE_ORDER));
        return options;
    }

    String label(ApplicationInfo app) {
        return app.loadLabel(packages).toString();
    }

    /** Display name for the usage log; the package name if it cannot be read. */
    String label(String app) {
        try { return label(packages.getApplicationInfo(app, 0)); }
        catch (PackageManager.NameNotFoundException ignored) { return app; }
    }

    private static boolean isGame(ApplicationInfo app) {
        return app.category == ApplicationInfo.CATEGORY_GAME || (app.flags & ApplicationInfo.FLAG_IS_GAME) != 0;
    }
}
