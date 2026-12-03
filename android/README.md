# Screen Session Timer for Android

This preview tests app detection, a countdown notification, and the screen lock on Android 9 or newer. It runs on the phone after setup.

## Try the preview

1. Install the APK and open **Screen Session Timer**. If you already have the preview, open the newer APK to update it in place.
2. Tap **Allow usage access**, select **Screen Session Timer**, then enable **Permit usage access** and go back.
3. If **Enable screen lock** is visible, tap it, select **Screen Session Timer** in Android's Accessibility settings, and turn on the service. The Accessibility shortcut is optional.
4. Tap **Allow timer notifications** so you can see the countdown in the notification shade and receive the cutoff warning.
5. Tap **Start one-minute test**. Open a game, YouTube, YouTube Kids, Netflix, or Disney+. Use **Choose additional apps** for a game the phone does not identify as a game.
6. Switch to Home or another untracked app, then return. The shared countdown should pause and resume within about a second. A five-minute break clears the time used.
7. Expect a warning with about ten seconds left, then a screen lock at zero. Unlock normally. The test ends after the lock request. To end it earlier, open Screen Session Timer and tap **Stop test**.

### If Android blocks Accessibility setup

Open **App info for restricted settings** from the timer. You can also go to **Settings → Apps → Screen Session Timer**. Tap the **three-dot menu → Allow restricted settings**, confirm if prompted, then return to the timer and tap **Enable screen lock** again. Menu labels can vary by phone. [Android setup help](https://support.google.com/android/answer/12623953)

### What the timer counts

Game menus, video browsing, and paused videos count while a tracked app is in the foreground. Chrome and other browsers are outside the default list. Split screen and picture-in-picture are outside the preview's scope.

Usage Access provides app foreground and background events. Accessibility is used for the screen-lock action. The service receives zero accessibility events and has no window-content or screenshot capability. App selections are saved locally.

## Build from source

Use JDK 17, Android SDK Platform 35, and Android SDK Build Tools 35.0.0. Set `ANDROID_HOME` to your Android SDK, or open this directory in Android Studio and let it configure the SDK.

In Windows PowerShell, run the build from this directory.

```powershell
.\gradlew.bat testDebugUnitTest assembleDebug
```

On macOS or Linux, use `./gradlew` with the same tasks. The debug APK is in `app/build/outputs/apk/debug/`.

For distributing preview updates, use the release build and sign with the same private signing key each time. Keep the application ID unchanged and increase `versionCode` for the next build. Install the new APK over the existing app to keep its selected apps. Keep the signing key outside the repo. [Android update requirements](https://developer.android.com/google/play/app-updates)
