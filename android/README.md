# Screen Session Timer for Android

This preview tests app detection, a countdown notification, and the screen lock on Android 9 or newer. It runs on the phone after setup.

## Try the preview

1. Install the APK and open **Screen Session Timer**. Use **Enable app detection** to turn on Screen Session Timer in Android's Accessibility settings. If Android blocks access for the sideloaded APK, open the app's Android **App info** and look for **Allow restricted settings** under the three-dot menu. [Android setup help](https://support.google.com/android/answer/12623953)
2. Allow timer notifications so you can see the countdown in the notification shade and receive the cutoff warning.
3. Tap **Start one-minute test**. Open a game, YouTube, YouTube Kids, Netflix, or Disney+. Use **Choose additional apps** for a game the phone does not identify as a game.
4. Switch to the home screen or another untracked app, then return. The shared countdown should pause and resume. A five-minute break clears the time used.
5. Expect a warning with about ten seconds left, then a screen lock at zero. Unlock normally. The test ends after the lock request. To end it earlier, open Screen Session Timer and tap **Stop test**.

The preview measures time in tracked foreground apps. Game menus, video browsing, and paused video inside those apps count too. Chrome and other browsers are outside the default list. Split screen and picture-in-picture are outside the preview's scope. The preview uses app-change events and keeps app selections on-device. It has no permission to retrieve window content, capture screenshots, or access the internet.

## Build from source

Use JDK 17, Android SDK Platform 35, and Android SDK Build Tools 35.0.0. Set `ANDROID_HOME` to your Android SDK, or open this directory in Android Studio and let it configure the SDK.

In Windows PowerShell, run the build from this directory.

```powershell
.\gradlew.bat testDebugUnitTest assembleDebug
```

On macOS or Linux, use `./gradlew` with the same tasks. The debug APK is in `app/build/outputs/apk/debug/`.

For distributing preview updates, use the release build and sign with the same private signing key each time. Keep the application ID unchanged and increase `versionCode` for the next build. Install the new APK over the existing app to keep its selected apps. Keep the signing key outside the repo. [Android update requirements](https://developer.android.com/google/play/app-updates)
