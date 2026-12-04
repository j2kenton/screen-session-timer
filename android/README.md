# Screen Session Timer for Android

This preview tests app detection, a countdown notification, and the screen lock on Android 9 or newer. It runs on the phone after setup.

![Android countdown showing 59:55 remaining over a fictional video](../docs/screenshot-android.jpg)

*Android countdown in a staged video scene.*

## Try the preview

1. Install the APK and open **Screen Session Timer**. If you already have the preview, open the newer APK to update it in place.
2. Tap **Allow usage access**, select **Screen Session Timer**, then enable **Permit usage access** and go back.
3. If **Enable screen lock** is visible, tap it, select **Screen Session Timer** in Android's Accessibility settings, and turn on the service. The Accessibility shortcut is optional.
4. Tap **Allow timer notifications** so you can check the countdown in the notification shade and receive warnings.
5. Tap **Start session** and open a game, YouTube, YouTube Kids, Netflix, or Disney+. The defaults are 60 minutes to stop and 70 minutes to screen lock. To check the cutoff quickly, select **Parent controls → Run one-minute test** instead.
6. Switch to Home or another untracked app, then return. The shared countdown should pause and resume within about a second. A five-minute break clears the time used.
7. Expect a warning with about ten seconds left until lock. Unlock normally afterward. To stop earlier, open **Parent controls → End session**.

### Parent controls

Android asks for the phone’s screen-lock credential when one is set. In **Limits and countdown**, set the time to stop and the total time before screen lock. The new limits apply when starting the next turn. Use **Set time remaining** during a session to change the current turn and keep its grace period before lock. **Start new turn** starts over with your defaults.

Turn on **Speak reminders** on the main screen to read warnings aloud using an installed English text-to-speech voice. Speech is off initially. The small countdown stays visible over tracked apps by default. Use **Show countdown over tracked apps** to hide it, or open the notification shade to check time. Use **Choose additional apps** for games Android does not identify automatically.

### If Android blocks Accessibility setup

Open **App info for restricted settings** from the timer. You can also go to **Settings → Apps → Screen Session Timer**. Tap the **three-dot menu → Allow restricted settings**, confirm if prompted, then return to the timer and tap **Enable screen lock** again. Menu labels can vary by phone. [Android setup help](https://support.google.com/android/answer/12623953)

### What the timer counts

Game menus, video browsing, and paused videos count while a tracked app is in the foreground. Chrome and other browsers are outside the default list. Split screen and picture-in-picture are outside the preview's scope.

Usage Access provides app foreground and background events. The Accessibility service draws the countdown and locks the screen. The service receives zero accessibility events and has no window-content or screenshot capability. App selections and limits are saved locally.

## Build from source

Use JDK 17, Android SDK Platform 35, and Android SDK Build Tools 35.0.0. Set `ANDROID_HOME` to your Android SDK, or open this directory in Android Studio and let it configure the SDK.

In Windows PowerShell, run the build from this directory.

```powershell
.\gradlew.bat testDebugUnitTest assembleDebug
```

On macOS or Linux, use `./gradlew` with the same tasks. The debug APK is in `app/build/outputs/apk/debug/`.

For distributing preview updates, use the release build and sign with the same private signing key each time. Keep the application ID unchanged and increase `versionCode` for the next build. Install the new APK over the existing app to keep its selected apps. Keep the signing key outside the repo. [Android update requirements](https://developer.android.com/google/play/app-updates)
