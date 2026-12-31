# Screen Session Timer

A screen-time timer with a shared countdown for games and video, optional spoken reminders, and a configurable cutoff.

- [Windows](#windows) tracks Roblox and supported video playback in Chrome. It can put the PC to sleep.
- [Android](#android) tracks games and video apps in the foreground. It can lock the phone.

![Windows countdown showing 36:52 remaining over a fictional game](docs/screenshot-windows.jpg)

![Android countdown showing 59:55 remaining over a fictional video](docs/screenshot-android.jpg)

*The timer overlays in staged game and video scenes.*

## Session limit, bedtime, and daily limit

- **Watch and play limit** applies the shared time budget. Switch it on or off in **Limits → Session limit** in the Windows control panel or Android **Parent controls**. Set the session time and its buffer separately — for example **60 minutes + 10 buffer** — so changing the session to 30 or 90 minutes keeps the same buffer. The buffer is the extra time after Time’s up before the device sleeps or locks; set it to **0** for no buffer.
- **Bedtime schedule** uses the device’s local time, including overnight hours such as 10 p.m. to 7 a.m. It has its own buffer, set separately from the session and daily buffers. The first tracked game or video after bedtime starts that buffer (ten minutes by default). If tracked activity stops, the device stays awake. Returning later that night uses the same deadline. A buffer of 0 means sleep or lock as soon as tracked activity is seen at bedtime.
- **Daily limit** adds up time across tracked games and videos on this device, including across separate sessions and restarts. Set **Hours per day** and its own buffer, or switch it off. It starts off, and the total resets at local midnight. Reaching the budget starts the daily buffer (ten minutes by default; 0 means no buffer). Taking a break or starting a new session keeps the daily total and its deadline.
- **Disable timer** pauses all three limits for the chosen number of hours. **Disable until I turn it back on** pauses them until you select **Enable timer now**. When the pause ends, the session gets a fresh turn and that day’s total and any existing deadlines still apply.

Warnings name the buffer before it starts, the overlay labels buffer time while it runs, and a zero buffer is called out explicitly — “No buffer” — at ten, five and one minute before the cutoff, so nobody is caught expecting extra time. Existing settings carry over: an old 60/70 session becomes 60 + 10, and bedtime and daily limits keep their previous ten minutes until you change them.

The overlay and reminders identify the next limit or cutoff, whichever is due first. Bedtime and daily cutoffs only sleep or lock the device during tracked activity. Switch to Home or an untracked app to stop counting on Android.

Both the Windows **Parent control panel** and Android **Parent controls** are arranged in the same four sections:

- **Today:** the current status, **Set time remaining**, **Start new turn**, **End turn**, **Disable timer**, **Set time or stop another device** and **View usage log**.
- **Limits:** **Session limit**, **Daily limit** and **Bedtime schedule**, then what counts: **Tracked apps** (Android) and **Bonus languages**.
- **Family:** whether this device is linked, **Set time or stop another device** and **Family network**.
- **This device:** timer health, **Run one-minute test**, **Automatic updates**, **Check for updates now**, and on Windows **Start with Windows**, **Change parent PIN** and **Exit timer**.

On Windows, choose a section from the list on the left, or press Ctrl+Tab to move to the next one. On Android, Parent controls opens on Today with the other sections below it; Back in a section returns to Today. On both, Today shows the status first, the everyday actions as compact chips under **Quick actions**, then the other sections as category rows under **Settings**, each with its current values underneath (for example **Limits — Session 60 + 10 min · Daily off · Bedtime on**), so you can see how things stand without opening each one.

**Alerts & countdown is separate, and needs no PIN or screen lock.** It holds **Alert sounds**, **Play a click on move**, **Speak reminders**, **Show countdown over tracked apps** and **Hide overlay for 5 minutes**. Open it from the Windows tray menu, or from the main screen of the Android app. Anyone using the device can change these, so a child can turn off the sounds, the spoken reminders and the countdown. None of them changes a limit: time still counts, and the device still sleeps or locks when it runs out. With all of them off, a Windows computer sleeps without a warning; a phone still shows its warning notifications.

Open **Bedtime schedule** or **Daily limit** from the Windows **Parent control panel** or Android **Parent controls**. Windows prompts for the parent PIN once when the control panel opens; everything inside it then works without another prompt until you close the panel. Android likewise confirms the device screen lock once when **Parent controls** opens, and returns there after each setting until you choose **Close**; without a secure screen lock (PIN, pattern or password) that only a parent knows, parent controls stay unavailable. The daily total is stored locally in the Windows account or Android profile running the app. Bedtime and the daily reset follow the device clock, so leave automatic date and time turned on on both Windows and Android; a changed clock moves bedtime and the midnight reset with it.

## Bonus languages

By default every video and game shares the session and daily limits. A parent can add **bonus languages**, each with its own time on top. Turn them on in **Limits → Bonus languages** in the Windows control panel or Android **Parent controls**. They are off until a parent adds at least one.

- **Bonus languages** are the ones you add. Each starts as **Unlimited**, and can be limited to its own number of minutes instead.
- **Premium** is everything else: games, and videos in every language you did not add. It all shares one budget, which is the session and daily limits.

Time comes out of whatever is playing. An hour of English uses the premium hour and leaves Hebrew alone; starting in Hebrew uses Hebrew's half hour and leaves the premium hour alone; switching between them charges each for its own part. If premium and bonus videos play at once, only premium is used. Of several bonus languages at once, the one with the least time left is used.

**When a language runs out, the video keeps playing.** From then on it uses premium time, and the child is told so: “Hebrew time is used up. You can keep watching, but it now uses your premium time. You have 25 minutes of premium time left.”

- **When the time comes back:** a language's minutes are for the turn, like the session limit, so a new turn or a five-minute break gives them back. Once the daily limit is used up they stay used until midnight. With the session limit off there are no turns, so the minutes are for the day.
- **A bonus language is not a break.** While one plays, the premium turn is paused: it is not used, and it does not start fresh.
- **Before a language runs out,** warnings come at ten, five and one minute. The notice that it now uses premium time comes once, and again only after the language's time has come back and run out again. While such a video plays, the countdown shows the premium time.
- **When premium time runs out as well,** it ends as it would for any other video, with its warnings and buffer.
- **With the session and daily limits both off,** premium time has no end, so a language's limit only tells the child that its time is used up. Nothing stops.
- **Landing on a premium video when premium time is used up,** after switching to a bonus language, gives two minutes to switch back: “You don’t have any time left for premium languages. Switch back to a video in Hebrew, or the computer will sleep in 2 minutes.” This replaces whatever was left of the buffer. The same happens when a bonus language runs out and there is no premium time left either.
- **Those two minutes are shared by the whole turn,** so going back and forth does not earn more. They build up again, one second for every five watched in something with time left. After a sleep or lock there are always at least 30 seconds to switch.
- **Bedtime** applies to every language.

Session and daily limit warnings end by naming the bonus languages that still have time, for example **To keep watching, switch to a video in Hebrew or Spanish.** The countdown shows it with each warning and throughout buffer time. All of these warnings are read out when **Speak reminders** is on. Bedtime warnings and a parent's stop leave the hint out, because those apply to every video.

These used to be called free languages and had no limits. Languages chosen then stay unlimited until a parent gives them a limit.

## Usage log

Each device keeps its own persistent usage log, so you can see how time was actually spent: sessions starting, pausing, resuming and entering buffer time; warnings shown; bedtime and daily limits being reached; cutoffs, sleep and lock; which tracked app or service was in use (app names only — never video titles, URLs or content; bonus-language playback is logged with its language and, on Android, how it was told, such as “Hebrew captions detected”); parent changes such as limits, time added, disabling and PIN or screen-lock unlocks, including incorrect PIN entries; tamper checks; and the timer starting, stopping and updating. Events are logged when they change, not every second.

Open **Today → View usage log** in the Windows **Parent control panel** or Android **Parent controls** — behind the same parent PIN or screen lock as the other parent controls. It opens on **Sessions**: what was used on this device, from when to when and for how long (for example **Roblox 16:02–16:47 · 45 min**), most recent first, grouped under **Today**, **Yesterday** and earlier dates, with the day's counted total (overlapping activity counts once) and the time in each bonus language shown separately (for example **Hebrew 30 min**). Once a language's own time is used up, its videos are logged and counted as premium. A session still running shows **–now** with the time so far; one whose end was never logged (the timer stopped first) says **end not recorded** rather than guessing. The **Raw log** tab shows every event, newest first under date headings. Both views update themselves while the window is open. You can copy the view shown, or clear the whole log. On Windows the log is `events.log` under `%LOCALAPPDATA%\RobloxTimerMvp`; on Android it is `usage.log` in the app's private storage. Each line carries the date and time. The log stays on the device and is never sent anywhere (copying it is up to you). To stop it growing without bound it rotates at 512 KB, keeping three older files (about 2 MB in total), and entries older than 90 days are dropped once a day. On Android the copied raw log is capped at the most recent part when it is very long.

## Set time remaining or stop another device

Link Windows PCs and Android phones running Screen Session Timer on your home network. Any linked device can change the time remaining for another device’s current turn, or stop that device immediately, after parent approval. Stopping needs no separate permission: a device that can set time can also stop another device.

1. Open **Family network** in the Windows **Parent control panel** or Android **Parent controls**. Enter the Windows parent PIN or confirm the Android screen lock.
2. On the first device, leave the family code blank and choose a family passphrase of at least 12 characters. Copy the generated code from **Family network**.
3. On each other device, open **Family network** and enter the same code and passphrase. Note each device’s name so you can pick it from the list later.
4. Choose **Family devices** inside **Family network**, or choose **Set time or stop another device** under **Today** or **Family** in the parent controls. The list shows reachable devices and how many are active. Active turns appear first, with the time left in each turn. Paused turns show the time they have left too. Select a device and enter the minutes, or choose **Stop now** and confirm to sleep or lock that device immediately. Stopping sets the time remaining in its current turn to zero, with no buffer, after a few seconds’ on-screen notice saying a parent stopped it. Once the device has slept or locked, waking and unlocking it starts the next turn, just as after a turn that ran out. An idle, waiting or disabled device simply sleeps or locks once and stays idle, waiting or disabled. The sending device uses the credentials saved when it joined. **Applied** or **Stopped** means the receiving timer confirmed. Bedtime and daily limits continue to apply. Your own device is not in the list; use its parent controls to end its turn.

To give a device a recognizable name, open **Family network** on that device and choose **Rename** on Windows or **Rename this device** on Android. Leave the name blank to use the original label. Names and turn status refresh while the picker is open. Older versions still appear with their original label and **Status unavailable**.

When joining, the app checks the passphrase with an available linked device. If the device is offline or runs an older version, the app asks before saving the link without confirmation. If an edit is rejected because the saved credentials differ, use **Update passphrase** in **Family network** so both devices have the same family passphrase. You can keep the same family code and device name.

Both devices need to be reachable on the same local network, with the Windows timer running or Android app detection enabled. If Windows Firewall prompts you, allow access on **Private networks**. Guest Wi-Fi may keep devices from seeing each other. Changes and stops sent while a device is unreachable are discarded, never queued for later. A device running an older version cannot be stopped remotely until it is updated; the sending device reports that no confirmation was received. Family commands travel directly between devices over an encrypted connection.

Use **Leave family** to unlink a device. If you lose access to a linked device, use a new family code and passphrase to relink the devices you keep.

## Windows

[**Download the ready-to-run Windows ZIP (x64)**](https://github.com/j2kenton/screen-session-timer/releases/latest/download/Screen-Session-Timer-Windows-x64.zip)

The release ZIP contains **Screen Session Timer.exe** and **Update Screen Session Timer.exe**. Extract it to use the app straight away. A Git clone or GitHub **Source code** download contains source files. Use the [build instructions](#build-and-update-from-a-local-clone) for either.

### Install on Windows

Give the child a separate standard (non-administrator) Windows account, keep the administrator account and its password parent-only, and install and run the timer in the child's account. Turn on **Require sign-in** on wake in Windows sign-in options, so a sleep cutoff cannot be waved away with a keypress. [Microsoft’s wake sign-in guide](https://support.microsoft.com/en-us/windows/security/securing-your-device)

1. Download the Windows ZIP above and choose **Extract All**. Put the files in a folder you plan to keep.
2. Open **Screen Session Timer.exe** from the top level of the extracted folder and set a parent PIN. **Update Screen Session Timer.exe** is next to it. If Explorer hides file extensions, both appear as **Application** files. Look for the blue stopwatch in the Windows tray, including under the **^** overflow menu.
3. For Roblox, use the blue **Roblox - Windows** app from the Microsoft Store. Join an experience and look for **Loading**, followed by the countdown after the 30-second grace period. [Roblox’s guide](https://en.help.roblox.com/hc/en-us/articles/40842585714196-Get-the-New-and-Improved-Roblox-App-in-the-Microsoft-Store)

The download is an unsigned Windows build. The source build instructions are below. **Start with Windows** is on by default for new installs, so the timer launches at sign-in; existing installs keep their current setting. Change it in the control panel. On a PC that already has an earlier build running, exit that build from its control panel before opening the new one.

#### Set up Chrome playback

1. In the extracted folder, open **Set Up Chrome.exe** and click **Register and open Chrome**.
2. In the Chrome profile that will play videos, open `chrome://extensions`, turn on **Developer mode**, then choose **Load unpacked**. Select the **chrome** folder inside the extracted ZIP. The setup helper can copy the folder path. [Chrome’s extension setup guide](https://developer.chrome.com/docs/extensions/get-started/tutorial/hello-world#load-unpacked)
3. Refresh any video tabs that were already open. Play a YouTube video and look for **Watching in Chrome** on the overlay. If Chrome is running but the extension stops reporting in, the tray shows a warning that it may be disabled or need reloading.

Run setup under the Windows account that will use the timer. If you move the extracted folder, run Chrome setup again and load the extension from the new path.

Chrome playback counted: YouTube (including Music and TV), YouTube Kids, Netflix, Disney+, Prime Video (`primevideo.com` only, not the `amazon.*` shops) and Twitch, in the profile with the extension. Only playback pages count, not browsing. Reload the extension after updating; Chrome may ask to approve the new sites.

> **What doesn't count on Windows:** other browsers; another Chrome profile, an Incognito window, or a Guest profile; playback while the extension is disabled or removed; and native or downloaded apps and downloaded videos, such as the YouTube or Netflix Windows apps.

Chrome's `ExtensionInstallForcelist` policy can force-install an extension and stop it being disabled, but only one published to the Chrome Web Store or self-hosted as a CRX with an update URL. It cannot force-install the unpacked folder above, so check from time to time that the extension is still enabled in the child's profile.

#### Update on Windows

To opt in, click the tray icon, open **Parent control panel**, enter the parent PIN once, and choose **This device → Automatic updates**. The updater checks after at least five minutes between turns and rechecks activity before restarting. ZIP installations use versioned GitHub releases and verify the download. Git clones automatically fast-forward a clean `master` checkout from the official `origin`. An update installs while Chrome is open unless it changes the Chrome bridge; then it waits for Chrome to be closed, and the timer keeps running meanwhile. If the Chrome extension changes, the last update result asks you to reload it from `chrome://extensions`.

1. Click the stopwatch in the Windows tray and choose **Parent control panel → This device → Check for updates now…**. If the timer is closed or its tray menu is from an older version, open **Update Screen Session Timer.exe** from the timer folder.
2. If the timer needs to restart and the control panel is closed, enter your parent PIN when it prompts you. With the panel already open, no second prompt appears.
3. The updater installs the latest release and reopens the timer. If it asks you to exit Chrome to update the bridge, close Chrome and run the updater again. If the extension changed, reload **Screen Session Timer** at `chrome://extensions` and refresh open video tabs.

If your folder doesn't have the updater yet, exit the timer from its control panel, download the [latest Windows ZIP](https://github.com/j2kenton/screen-session-timer/releases/latest/download/Screen-Session-Timer-Windows-x64.zip), and extract it into the same folder, replacing the existing app files. That adds the updater for next time.

Your PIN, limits, daily total, overlay position, and sound preferences are saved under `%LOCALAPPDATA%\RobloxTimerMvp`, separate from the app files. They carry over when you reopen the timer under the same Windows account. Restarting the app resumes the current turn, including an expired turn waiting for a parent, so closing and reopening it does not grant more time. If the file holding today’s total is deleted or damaged while the daily limit is on, that day counts as used up until midnight. A parent can switch the daily limit off to allow more time.

### Use the timer

Hover the tray icon for time left this session, today, and bedtime; the same status is at the top of the parent control panel. Clicking the countdown opens the parent control panel (PIN required). Left-click or right-click the tray icon to open its menu. It groups the overlay controls and **Alerts & countdown**, which need no PIN, above a divider. Below it, **Parent control panel** carries a padlock: enter the parent PIN once and every parent control is in that one panel, with no further PIN prompts until you close it.

| To do this | Use this control |
| --- | --- |
| Change the current turn | **Set time remaining** in the control panel. This keeps the current buffer after Time’s up. |
| Change session limits | **Limits → Session limit** in the control panel. Changes apply immediately and count time already used. The starting settings are **60 minutes + 10 buffer**. Set the buffer to 0 for a strict cutoff. |
| Set overnight hours | **Bedtime schedule** in the control panel. Enter local start and end times in 24-hour format, plus the bedtime buffer in minutes (0 for none). |
| Set a shared daily budget | **Daily limit** in the control panel. Enter hours per day plus the daily buffer in minutes (0 for none). The total resets at local midnight. |
| Hear warnings | **Alerts & countdown → Speak reminders** in the tray menu (no PIN). Windows reads each reminder aloud using the installed system voice. **Alert sounds** there chooses when reminders chime: **Off**, **Key moments** or **All reminders**. |
| Disable the timer | Select **Disable timer** in the control panel. Select **Enable timer now** to turn it back on early. |
| Give a language its own time | **Bonus languages** in the control panel. Enable it, start typing a language name or code (such as Hebrew or `he`), choose a suggestion, then set that language to **Unlimited** or **Limited to** a number of minutes. When those run out, its videos keep playing on premium time. See [Bonus languages](#bonus-languages). |
| Move or hide the overlay | Use an edge arrow to move it. Use **−** to hide it until the next warning, or **Hide overlay for 5 minutes** in the tray menu or its **Alerts & countdown** window. **Show overlay now** brings it back. Untick **Show countdown over tracked apps** in the same window to hide the countdown permanently; reminders still follow **Alert sounds** and **Speak reminders**, and limits still apply. The timer keeps counting while hidden. |
| Check the cutoff quickly | **This device → Run one-minute test…** in the control panel starts a temporary one-minute session with no buffer (the computer really sleeps if something is still playing). The previous turn is restored afterwards — on wake and unlock, by stopping the test in the panel, or automatically after ten minutes. |
| See how time was used | **Today → View usage log** in the control panel. Copy or clear the log there. |
| Hand off to another child | Use **×** and enter the parent PIN, or **End turn** in the control panel. The timer waits for the next activity and starts a fresh turn. **Exit timer** in the control panel closes the program. |

![Windows Bedtime schedule dialog with a 22:00 start and 07:00 end](docs/windows-bedtime-settings.png)

![Windows Daily limit dialog enabled and set to 1.5 hours per day](docs/windows-daily-limit-settings.png)

After Time’s up, the visible overlay gives a gentle border pulse every few seconds. Minimize it to hide it until the next reminder.

Bonus languages work on Chrome videos. The Chrome extension reports each playing video's detected language. On YouTube it reads the caption track metadata for the video that is playing (the auto-generated captions give the spoken language), fetching the video's watch page when you have clicked through from another video. Otherwise it uses the title, for languages with a distinctive script such as Hebrew. Subtitles and on-screen captions are not used, because they can be switched to another language without the video being in it, so a Netflix show is usually premium. A video whose language cannot be detected is premium, and so is Roblox. On Android, bonus languages have their own setup; see [Bonus languages on Android](#bonus-languages-on-android).

A five-minute break resets the session. If a turn is interrupted mid-play (the PC sleeps, or the timer crashes or restarts), it carries on with the time it had left when it comes back within half an hour; after a longer interruption the next turn starts fresh. Roblox and Chrome share the countdown, and simultaneous activity counts once. YouTube’s inline player counts when it plays an actual video. YouTube Kids, Netflix, Disney+, Prime Video and Twitch are covered on their playback pages. Playback still counts in a background tab. Pause or close the video to take a break.

### Limits and privacy

The cutoff requests sleep for the whole PC. The test suite simulates sleep, so verify the sleep and wake behavior on the PC where you plan to use it.

Treat the timer as a deterrent, not enforcement. It runs inside the child's own Windows account, so the parent PIN protects the timer's controls but cannot make it tamper-proof: a determined child with administrator access, or enough access to that same account, can close the timer, disable or remove the Chrome extension, change its settings, or simply use another account or browser. A separate standard account, a parent-only administrator password, sign-in on wake, and the parent PIN raise the bar; they do not remove it. If you need a hard limit a child cannot switch off, pair this with operating-system family controls or a managed device.

After a session cutoff, a confirmed Windows wake and unlock starts a fresh turn automatically. If Windows cannot confirm both, the turn stays expired. The overlay points to **Start new turn** in the control panel and requests sleep again if tracked activity is still running after the one-minute reminder. The daily budget and bedtime deadline still apply.

Roblox detection uses the game process’s local network activity and can vary across builds and experiences. The Chrome extension reports the service name, playback state, and detected language to the desktop app. The app stores its PIN hash, preferences, and usage log (`events.log`) under `%LOCALAPPDATA%\RobloxTimerMvp` on the PC. The log also records settings changed outside the timer, a missing PIN file, and runs that did not shut down cleanly; see [Usage log](#usage-log) for what is recorded and how long it is kept.

### Build and update from a local clone

Clone the repo to a folder you plan to keep.

```powershell
git clone https://github.com/j2kenton/screen-session-timer.git
cd screen-session-timer
```

Open the clone in Explorer and double-click **Build Windows.cmd**, next to **README.md**. This uses the compiler included with .NET Framework on 64-bit Windows. When the build succeeds, open **bin** in the clone. Run **Screen Session Timer.exe**. **Update Screen Session Timer.exe** is in the same folder. The **bin** folder is generated locally after `git clone` or `git pull` when you run the build.

If the build fails, the window stays open with the error. The [ready-to-run Windows ZIP](https://github.com/j2kenton/screen-session-timer/releases/latest/download/Screen-Session-Timer-Windows-x64.zip) avoids the build step.

For Chrome playback, run `.\install-chrome.ps1` to register the bridge and print the extension folder path. In `chrome://extensions`, enable **Developer mode** and **Load unpacked** from that path, then refresh any open video tabs. If Chrome previously loaded the extension from a ZIP folder, remove that copy before loading the one from the clone. If you used **Start with Windows** before, select it again in the cloned build’s control panel so Windows launches that copy at sign-in.

For future updates, choose **This device → Check for updates now…** in the timer's control panel or open **Update Screen Session Timer.exe** from the clone's `bin` folder. It closes the running copy with your approval, uses `update.ps1` to fast-forward and rebuild the checkout, and reopens the timer. Commit or stash any local edits before using it.

If the clone has no updater executable yet, run `git pull --ff-only` in the clone and run **Build Windows.cmd**. When this copy of the timer is already running, the build asks for the parent PIN in the timer window. It rebuilds and reopens the timer after approval. For older copies that cannot receive the prompt, use **Exit timer** in the control panel and run the build again.

If the updater asks you to reload the Chrome extension, use **Reload** on its existing card at `chrome://extensions` and refresh open video tabs. The ZIP and the clone both keep your settings under the same Windows account. [Chrome’s extension reload guide](https://developer.chrome.com/docs/extensions/get-started/tutorial/hello-world#reload-the-extension)

#### Run tests or make a ZIP

Use `.\build.ps1 -Test` for the full test suite, which requires Node.js. Use `.\package.ps1` to create a portable ZIP in `bin\`.

## Android

The Android preview runs on Android 9 or newer.

### Install and use on Android

1. Install the APK and open **Screen Session Timer**. If you need an APK, [build it from source](#build-android-from-source). If you already have the preview, open the newer APK to update it in place.
2. Tap **Allow usage access**, select **Screen Session Timer**, then enable **Permit usage access** and go back.
3. If **Enable screen lock** is visible, tap it, select **Screen Session Timer** in Android's Accessibility settings, and turn on the service. The Accessibility shortcut is optional.
4. For countdown and warning notifications, tap **Allow timer notifications**. Tracking and screen lock use Usage Access and the Accessibility service.
5. Open a game or a video app, such as YouTube, YouTube Kids, Netflix, or Disney+. The countdown starts automatically once the permissions are enabled. The defaults are 60 minutes to stop plus a 10-minute buffer before screen lock. To check the cutoff quickly, select **Parent controls → Run one-minute test**.
6. Switch to Home or another untracked app, then return. The shared countdown should pause and resume within about a second. A five-minute break clears the time used. The current turn is saved on the phone, so force-stopping the app, toggling Accessibility, rebooting or updating does not start a fresh turn; time while the service was off counts against a turn that was running, and a paused turn still needs its five-minute break after the service returns. A turn that was running when the phone rebooted or the service stopped starts fresh if the timer is off for half an hour or more.
7. Expect a warning with about ten seconds left until lock. After the session limit locks the phone, a verified device unlock starts a fresh turn automatically. If the app cannot verify the unlock, use **Parent controls → Start new turn**. The phone tries to lock again after a one-minute reminder if tracked activity continues.

### Parent controls

**Alerts & countdown** and **Parent controls** are below the divider. The padlock closes when Android has a device screen lock configured.

Choose **Disable timer** under **Parent controls** to suspend tracking. While disabled, use **Enable timer now** to turn it back on early.

Android asks for the phone’s screen-lock credential once when opening **Parent controls**; after each setting it returns there without asking again, until you choose **Close**. A secure screen lock (PIN, pattern, or password, not swipe or none) is required to change the limits, bedtime schedule, or timer pause, and that credential must be parent-only: if the child knows the device PIN, or their fingerprint or face is enrolled, they can open **Parent controls** and change the limits themselves. As on Windows, this is a deterrent rather than enforcement against a child who can reach Android Settings and turn off the app's permissions or uninstall it. In **Limits → Session limit**, set the session time and the buffer after it (0 for no buffer). **Bedtime schedule** and **Daily limit** each have their own buffer setting. Changes apply immediately, including time already used in the current turn. Use **Set time remaining** to give the current turn a different amount of time. **Start new turn** starts over with your defaults.

**Parent controls → This device → Timer health** shows whether usage access, the accessibility service and timer notifications are still on, with fix steps, and records if any of them is turned off or the timer last stopped without a clean shutdown (restart, update, force-stop or crash) until a parent marks it seen. The main screen also flags anything currently off.

For direct APK installs, open **Parent controls → This device → Automatic updates → Turn on**. When Android opens its settings, allow installs from Screen Session Timer. The app checks GitHub in the background, verifies the APK, and attempts to install it. If Android needs approval, tap the update notification or **Approve app update** on the main screen. Android controls when scheduled checks run and when install confirmation is required. A parent can also check once at any time with **Parent controls → This device → Check for updates now**, whether or not automatic updates are on; the check waits until the current turn ends, and Android may still ask for install approval. [Android installer rules](https://developer.android.com/reference/android/content/pm/PackageInstaller.SessionParams#setRequireUserAction(int))

On the app’s main screen, open **Alerts & countdown** (no screen lock needed) and turn on **Speak reminders** to read warnings aloud using an installed English text-to-speech voice, preferring one for the device's region (the reminders are in English, so other voices are not used). Speech is off initially. **Alert sounds** in the same window chooses when reminders chime instead: **Off**, **Key moments** (Time's up and the final ten seconds, the default on new installs, matching Windows) or **All reminders** (every reminder, as before; installs updated from an earlier version keep this); a spoken reminder replaces the chime, and chimes use the notification sound so silent mode and Do Not Disturb still apply. **Play a click on move** adds a click when the countdown moves corners. **Parent controls → Limits → Tracked apps** lists the installed games and video apps that already count, and lets you add others; see [What the timer counts](#what-the-timer-counts).

Swipe the small countdown left, right, up, down, or diagonally to move it to another corner. A drag into the middle sends it to the opposite corner. The timer remembers its position. Tap the countdown for **Parent controls**, and use Back to return to the game or video. To hide the overlay for good, turn off **Show countdown over tracked apps** in **Alerts & countdown** on the main screen; **Hide overlay for 5 minutes** there hides it for now. The timer stays available in the notification shade.

With TalkBack, focus the countdown and use its accessibility actions to move it to another corner or hide it for five minutes instead of swiping. Swipe the countdown outward toward its screen edge to hide it for five minutes or until the next warning, whichever comes first. To bring it back early, swipe down and tap **Show overlay now** on the countdown notification. Expand the notification if needed. Time keeps counting while the overlay is hidden.

### If Android blocks Accessibility setup

Open **App info for restricted settings** from the timer. You can also go to **Settings → Apps → Screen Session Timer**. Tap the **three-dot menu → Allow restricted settings**, confirm if prompted, then return to the timer and tap **Enable screen lock** again. Menu labels can vary by phone. [Android setup help](https://support.google.com/android/answer/12623953)

### Bonus languages on Android

[Bonus languages](#bonus-languages) work the same way on Android. Turn them on in **Parent controls → Limits → Bonus languages**, choose the languages, tap each one to set its time, and choose which video apps they apply to (YouTube, YouTube Kids, Netflix and Disney+ by default, and you can add any other video app that counts; games are always premium). The overlay shows the time left in the language that is playing, or says it is unlimited, or shows the premium time (**Premium · 24:10 left**) once the language's own time is used up, and the usage log records how the language was told (for example **Hebrew captions detected**). On Android an open video app counts even while browsing or paused, and that time is premium. Warnings name only the languages that can be detected with the access below; without either permission, no language is suggested.

Android has no way to ask an app which audio or caption track is playing, so this is inference from what is visible: captions on screen first, then the playing video's title from its media session. Other title-like text on screen is used only when an app plays something without giving a title, so Hebrew suggestions, comments or a Hebrew-language phone do not make an English video count as Hebrew. Languages with a distinctive script (such as Hebrew) can be recognised from any of those; the listed Latin-script languages are recognised only from caption wording. If the language cannot be told, the video is premium, and so are browsing and paused videos. A Hebrew title on an English video would be read as Hebrew, and captions in another language than the audio would label the video by the captions. A new title is checked within a couple of seconds; without notification access, a verdict from captions can last up to 45 seconds after they end.

Two one-time Android settings, both linked from the Bonus languages screen, make detection possible; without them every video is premium, and **Timer health** says which is missing while bonus languages are on:

1. **Open accessibility settings** and turn on **Screen Session Timer bonus languages**. This is a second, separate accessibility service from the timer's own (which still never reads window content). It looks at visible captions and titles only inside the apps chosen for bonus languages, skips password fields, and does nothing while bonus languages are off. The text is checked on the device and discarded; only the language verdict is kept.
2. **Open notification access settings** and allow **Screen Session Timer bonus languages**. Android requires notification access before an app may read active media sessions (the playing title). Notifications themselves are never read.

### What the timer counts

The timer tries to identify games and videos by itself: it counts any app Android marks as a game or video app, plus YouTube, YouTube Kids, Netflix and Disney+. Nothing needs to be ticked for these. **Parent controls → Limits → Tracked apps** shows which of them are on the device. The tick list below them is optional and only adds apps, such as a game or video app that Android does not mark as one. The mark comes from the app or the store that installed it, so an app for making videos can carry it too. An app that counts automatically cannot be excluded.

Game menus, video browsing, and paused videos count while a tracked app is in the foreground. Chrome and other browsers are outside the default list. A tracked app in split screen or picture-in-picture counts while its window is on screen, even if another app has focus.

Usage Access provides app foreground and background events. The Accessibility service draws the countdown, locks the screen, and receives window-change events only to know which apps are on screen in split screen or picture-in-picture. It has no window-content or screenshot capability. The separate, opt-in bonus-language reader is the only part that can see visible text, and only as described under [Bonus languages on Android](#bonus-languages-on-android). App selections, limits, the current turn and the usage log are saved locally; see [Usage log](#usage-log).

### Build Android from source

Use JDK 17, Android SDK Platform 35, and Android SDK Build Tools 35.0.0. Set `ANDROID_HOME` to your Android SDK, or open the [`android` project folder](android/) in Android Studio and let it configure the SDK.

From the repo root in Windows PowerShell, run the following commands.

```powershell
cd android
.\gradlew.bat testDebugUnitTest assembleDebug
```

On macOS or Linux, run `cd android` and `./gradlew testDebugUnitTest assembleDebug`. From the repo root, find the debug APK in `android/app/build/outputs/apk/debug/`.

For distributing preview updates, use the release build and sign with the same private signing key each time. Keep the application ID unchanged and increase `versionCode` for the next build. Install the new APK over the existing app to keep its selected apps. Keep the signing key outside the repo. [Android update requirements](https://developer.android.com/google/play/app-updates)

## Releases and automatic updates

Automatic updates use the latest stable GitHub Release, and releases are automatic: **every merge to `master` publishes one**, so a merged change reaches devices with automatic updates on without anyone remembering to cut a release. Put `[no release]` in the merge commit message to skip a release (for example for docs-only changes); the next merge then releases everything since the last release.

Before anything is published, the test gate must pass: the Chrome extension tests, the Android unit tests, and the Windows build with its self-tests (`.github/workflows/tests.yml`, also run by CI on every pull request). A failing gate means no release.

Versioning is derived from the commit count, so it cannot be forgotten or go backwards: the version name, release tag, Windows assembly version and Chrome extension version are `0.4.<commits>` (tag `v0.4.<commits>`), and the Android `versionCode` is `1000 + <commits>`. Each release carries exactly the two assets the updaters expect, `Screen-Session-Timer-Windows-x64.zip` and the signed `Screen-Session-Timer-Android.apk`. Re-running a release that already published both assets is a no-op; a half-published release fails loudly instead of being overwritten.

The Android APK must be signed with the same key as the installed app. That key lives only in GitHub Secrets (Settings → Secrets and variables → Actions), never in the repo:

- `ANDROID_KEYSTORE_BASE64` — the release keystore file, base64-encoded
- `ANDROID_KEYSTORE_PASSWORD` — the keystore password
- `ANDROID_KEY_ALIAS` — the signing key alias
- `ANDROID_KEY_PASSWORD` — the signing key password

If any secret is missing, the release workflow fails with a message naming it, and nothing is published.

On each device, update checks are visible: outcomes (checking, up to date with versions, waiting for the current turn to end, downloaded, approval needed, installed, failed with the reason) are written to the [usage log](#usage-log), and Parent controls show the installed version and the last check result and time.

## License

[MIT](LICENSE)
