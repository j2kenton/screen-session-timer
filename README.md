# Roblox Session Timer

A Windows desktop timer for Roblox and video playback in Chrome. It uses the Roblox process’s local UDP socket count to estimate whether an experience is open. The detection rule was tested on one PC and can vary across Roblox builds and experiences.

## Build and run

From Windows PowerShell on 64-bit Windows, run:

```powershell
.\build.ps1
```

The executable is `bin\Roblox Session Timer.exe`. Open it and set a parent PIN on the first launch. The app stores the hashed PIN, overlay preferences, and event log under `%LOCALAPPDATA%\RobloxTimerMvp`. The tray menu includes an optional **Start with Windows** setting.

## Set up Chrome

1. Build the app, then run `.\install-chrome.ps1` from PowerShell. It registers the local bridge for the current Windows user and prints the extension folder.
2. Open `chrome://extensions` in a regular Chrome profile, turn on **Developer mode**, and select **Load unpacked**. Select the printed `chrome` folder.
3. Exit the previous timer from the tray and open the new executable. Reload any YouTube, YouTube Kids, or Netflix tab that was already open.

Only advancing video on YouTube, YouTube Kids, or Netflix watch pages counts. Playback keeps counting in a background tab, an unfocused Chrome window, or picture-in-picture. Pause or close the video to stop counting it. Video calls and browse-page previews are outside the counting rule, and a supported video playing alongside a call keeps counting. The extension sends a playback heartbeat with the service name through Chrome’s native messaging API. Chrome playback has no loading grace. It shares the countdown with Roblox, so simultaneous playback and gameplay count once.

## Timer behavior

- Each detected entry into an experience gets a 30-second loading grace. The timer then counts down from 60 minutes of play. Returning to Roblox Home pauses it. A five-minute break resets the session.
- The overlay warns at 10 and 5 minutes remaining, at time’s up, and at 5 and 9 minutes over. The final 10-second countdown ends with a Windows sleep request.
- The edge arrows move the overlay to another corner. **−** hides it until the next warning. The tray also offers a five-minute hide and **Show overlay now**. The session timer keeps counting while the overlay is hidden.
- **×** asks for the parent PIN, ends the current turn, and waits for the next experience. The tray also provides a separate parent-protected **Exit** action for quitting the app.

## Verify

```powershell
.\build.ps1 -Test
```

The full test command also requires Node.js. It covers session timing, the sleep request, parental controls, the overlay, Chrome playback filtering, and the local bridge. The sleep test is simulated. The UI test briefly opens an overlay and saves preview images under `bin\`.
