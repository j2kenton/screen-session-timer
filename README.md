# Screen Session Timer

A screen-time timer with a shared countdown for games and video, optional spoken reminders, and a configurable cutoff.

- [Windows](#windows) tracks Roblox and supported video playback in Chrome. It can put the PC to sleep.
- [Android](#android) tracks games and supported video apps in the foreground. It can lock the phone.

![Windows countdown showing 36:52 remaining over a fictional game](docs/screenshot-windows.jpg)

![Android countdown showing 59:55 remaining over a fictional video](docs/screenshot-android.jpg)

*The timer overlays in staged game and video scenes.*

On either platform, **Disable for** starts at one hour. Use **−** or **+** to adjust it. **Disable until I turn it back on** stays in effect until you choose **Enable timer now**. The setting survives restarts. When tracking resumes, it starts a fresh turn.

## Windows

[**Download for Windows (x64)**](https://github.com/j2kenton/screen-session-timer/releases/latest/download/Screen-Session-Timer-Windows-x64.zip)

The ZIP is the quickest first install. If you plan to update frequently, [clone the repository once](#build-and-update-from-a-local-clone) and run `.\update.ps1` for future updates.

### Install on Windows

1. Download the Windows ZIP above and **extract the entire archive** to a folder you plan to keep.
2. Open **Screen Session Timer.exe** from that folder and set a parent PIN. Look for the blue stopwatch in the Windows tray, including under the **^** overflow menu.
3. For Roblox, use the blue **Roblox - Windows** app from the Microsoft Store. Join an experience and look for **Loading**, followed by the countdown after the 30-second grace period. [Roblox’s guide](https://en.help.roblox.com/hc/en-us/articles/40842585714196-Get-the-New-and-Improved-Roblox-App-in-the-Microsoft-Store)

The download is an unsigned Windows build. The source build instructions are below. To launch the timer at sign-in, select **Start with Windows** in its tray menu. On a PC that already has an earlier build running, exit that build from the tray before opening the new one.

#### Set up Chrome playback

1. In the extracted folder, open **Set Up Chrome.exe** and click **Register and open Chrome**.
2. In the Chrome profile that will play videos, open `chrome://extensions`, turn on **Developer mode**, then choose **Load unpacked**. Select the **chrome** folder inside the extracted ZIP. The setup helper can copy the folder path. [Chrome’s extension setup guide](https://developer.chrome.com/docs/extensions/get-started/tutorial/hello-world#load-unpacked)
3. Refresh any video tabs that were already open. Play a YouTube video and look for **Watching in Chrome** on the overlay.

Run setup under the Windows account that will use the timer. If you move the extracted folder, run Chrome setup again and load the extension from the new path.

#### Update a ZIP install

Exit Screen Session Timer from the tray. Download a newer ZIP and extract it into the **same folder**, replacing the app files. If Windows says the Chrome bridge is in use, exit Chrome and try extracting again. Reopen the timer. If the release includes Chrome extension changes, reload **Screen Session Timer** at `chrome://extensions` and refresh open video tabs.

Your PIN, default limits, overlay position, and sound preferences are saved under `%LOCALAPPDATA%\RobloxTimerMvp`, separate from the app files. They carry over when you reopen the timer under the same Windows account. Restarting the app starts a fresh countdown, so update between turns.

### Use the timer

| To do this | Use this control |
| --- | --- |
| Change the current turn | **Set time remaining** in the tray. This keeps the current gap between Time’s up and sleep. |
| Change future turns | **Default limits** in the tray. The starting settings are **60 minutes** to Time’s up and **70 minutes** to sleep. Set them equal for a strict cutoff. |
| Hear warnings | Select **Sounds → Speak reminders** in the tray. Windows reads each reminder aloud using the installed system voice. |
| Disable the timer | Select **Disable timer** in the tray and enter the parent PIN. Select **Enable timer now** to turn it back on early. |
| Move or hide the overlay | Use an edge arrow to move it. Use **−** to hide it until the next warning, or use the tray’s five-minute hide. **Show overlay now** brings it back. The timer keeps counting while hidden. |
| Hand off to another child | Use **×** and enter the parent PIN. The timer waits for the next activity and starts a fresh turn. **Exit** in the tray closes the program. |

After Time’s up, the visible overlay gives a gentle border pulse every few seconds. Minimize it to hide it until the next reminder.

A five-minute break resets the session. Roblox and Chrome share the countdown, and simultaneous activity counts once. YouTube’s inline player counts when it plays an actual video. YouTube Kids and Netflix are covered on their watch pages. Playback still counts in a background tab. Pause or close the video to take a break.

### Limits and privacy

The cutoff requests sleep for the whole PC. The test suite simulates sleep, so verify the sleep and wake behavior on the PC where you plan to use it. Configure Windows to require sign-in after waking if you want an adult to unlock it. The parent PIN protects the timer’s own controls. [Microsoft’s wake sign-in guide](https://support.microsoft.com/en-us/windows/security/securing-your-device)

Roblox detection uses the game process’s local network activity and can vary across builds and experiences. The Chrome extension reports the service name and playback state to the desktop app. The app stores its PIN hash, preferences, and activity log under `%LOCALAPPDATA%\RobloxTimerMvp` on the PC.

### Build and update from a local clone

In Windows PowerShell with Git installed, clone the repo to a folder you plan to keep and build it once.

```powershell
git clone https://github.com/j2kenton/screen-session-timer.git
cd screen-session-timer
.\build.ps1
& '.\bin\Screen Session Timer.exe'
```

For Chrome playback, run `.\install-chrome.ps1` to register the bridge and print the extension folder path. In `chrome://extensions`, enable **Developer mode** and **Load unpacked** from that path, then refresh any open video tabs. If Chrome previously loaded the extension from a ZIP folder, remove that copy before loading the one from the clone. If you used **Start with Windows** before, select it again in the cloned build’s tray menu so Windows launches that copy at sign-in.

For future updates, exit the timer from the tray and run this in the **same clone**:

```powershell
.\update.ps1
```

The script fast-forwards your Git branch, rebuilds in the same `bin` folder, and starts the timer. It stops if Git reports local edits. If it asks you to exit Chrome to update the bridge, close Chrome and run the script again. If it asks you to reload the Chrome extension, use **Reload** on its existing card at `chrome://extensions` and refresh any open video tabs. [Chrome’s extension reload guide](https://developer.chrome.com/docs/extensions/get-started/tutorial/hello-world#reload-the-extension)

If your clone predates `update.ps1`, run `git pull --ff-only` once to get it. The ZIP and the clone both keep your settings under the same Windows account.

#### Run tests or make a ZIP

Use `.\build.ps1 -Test` for the full test suite, which requires Node.js. Use `.\package.ps1` to create a portable ZIP in `bin\`.

## Android

The Android preview runs on Android 9 or newer.

### Install and use on Android

1. Install the APK and open **Screen Session Timer**. If you need an APK, [build it from source](#build-android-from-source). If you already have the preview, open the newer APK to update it in place.
2. Tap **Allow usage access**, select **Screen Session Timer**, then enable **Permit usage access** and go back.
3. If **Enable screen lock** is visible, tap it, select **Screen Session Timer** in Android's Accessibility settings, and turn on the service. The Accessibility shortcut is optional.
4. Tap **Allow timer notifications** so you can check the countdown in the notification shade and receive warnings.
5. Open a game, YouTube, YouTube Kids, Netflix, or Disney+. The countdown starts automatically once the permissions are enabled. The defaults are 60 minutes to stop and 70 minutes to screen lock. To check the cutoff quickly, select **Parent controls → Run one-minute test**.
6. Switch to Home or another untracked app, then return. The shared countdown should pause and resume within about a second. A five-minute break clears the time used.
7. Expect a warning with about ten seconds left until lock. After unlocking, go to Home or an untracked app before opening a tracked app again. To reset the current turn earlier, use **Parent controls → End session**. The timer starts a fresh countdown on the next tracked app.

### Parent controls

Choose **Disable timer** under **Parent controls** to suspend tracking. While disabled, use **Enable timer now** to turn it back on early.

Android asks for the phone’s screen-lock credential when one is set. In **Limits and countdown**, set the time to stop and the total time before screen lock. The new limits apply when starting the next turn. Use **Set time remaining** during a session to change the current turn and keep its grace period before lock. **Start new turn** starts over with your defaults.

Turn on **Speak reminders** on the main screen to read warnings aloud using an installed English text-to-speech voice. Speech is off initially. The small countdown stays visible over tracked apps by default. Use **Show countdown over tracked apps** to hide it, or open the notification shade to check time. Use **Choose additional apps** for games Android does not identify automatically.

### If Android blocks Accessibility setup

Open **App info for restricted settings** from the timer. You can also go to **Settings → Apps → Screen Session Timer**. Tap the **three-dot menu → Allow restricted settings**, confirm if prompted, then return to the timer and tap **Enable screen lock** again. Menu labels can vary by phone. [Android setup help](https://support.google.com/android/answer/12623953)

### What the timer counts

Game menus, video browsing, and paused videos count while a tracked app is in the foreground. Chrome and other browsers are outside the default list. Split screen and picture-in-picture are outside the preview's scope.

Usage Access provides app foreground and background events. The Accessibility service draws the countdown and locks the screen. The service receives zero accessibility events and has no window-content or screenshot capability. App selections and limits are saved locally.

### Build Android from source

Use JDK 17, Android SDK Platform 35, and Android SDK Build Tools 35.0.0. Set `ANDROID_HOME` to your Android SDK, or open the [`android` project folder](android/) in Android Studio and let it configure the SDK.

From the repo root in Windows PowerShell, run the following commands.

```powershell
cd android
.\gradlew.bat testDebugUnitTest assembleDebug
```

On macOS or Linux, run `cd android` and `./gradlew testDebugUnitTest assembleDebug`. From the repo root, find the debug APK in `android/app/build/outputs/apk/debug/`.

For distributing preview updates, use the release build and sign with the same private signing key each time. Keep the application ID unchanged and increase `versionCode` for the next build. Install the new APK over the existing app to keep its selected apps. Keep the signing key outside the repo. [Android update requirements](https://developer.android.com/google/play/app-updates)

## License

[MIT](LICENSE)
