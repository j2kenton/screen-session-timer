# Screen Session Timer

A Windows desktop timer for Roblox and video playback in Chrome. It uses the Roblox process’s local UDP socket count to estimate whether an experience is open. The detection rule was tested on one PC and can vary across Roblox builds and experiences.

## Build and run

From Windows PowerShell on 64-bit Windows, run:

```powershell
.\build.ps1
```

The executable is `bin\Screen Session Timer.exe`. Open it and set a parent PIN on the first launch. The tray menu includes an optional **Start with Windows** setting. The app keeps its existing PIN, preferences, and event log under the original `%LOCALAPPDATA%\RobloxTimerMvp` directory.

## Set up Chrome

1. Build the app, then run `.\install-chrome.ps1` from PowerShell. It registers the local bridge for the current Windows user and prints the extension folder.
2. Open `chrome://extensions` in a regular Chrome profile, turn on **Developer mode**, and select **Load unpacked**. Select the printed `chrome` folder.
3. Exit the previous timer from the tray and open the new executable. Reload any YouTube, YouTube Kids, or Netflix tab that was already open.

The extension counts advancing video on YouTube, including the inline player on Home, feeds, and search pages. Muting a playing video keeps it eligible. YouTube Kids and Netflix use their watch pages. Playback keeps counting in a background tab, an unfocused Chrome window, or picture-in-picture. Pause or close the video to stop counting it. Video calls and static thumbnails leave the timer idle unless a supported video is also playing. The extension sends a playback heartbeat with the service name through Chrome’s native messaging API. Chrome playback has no loading grace. It shares the countdown with Roblox, so simultaneous playback and gameplay count once.

## Timer behavior

- Each detected entry into a Roblox experience gets a 30-second loading grace. Returning to Roblox Home pauses the timer while Chrome playback is inactive. A five-minute break resets the session.
- **Default limits** lets a parent set Time’s up and the sleep cutoff for future turns. The starting defaults are 60 minutes and 70 minutes of counted activity. Set them equal for a strict cutoff.
- **Set time remaining** immediately adjusts the current countdown and keeps that turn’s gap between Time’s up and sleep. Both settings are PIN protected.
- Reminders follow the active limits. The app uses the 10- and 5-minute notices when those points are still ahead, then warns at Time’s up, 5 minutes over when applicable, and one minute before sleep. The final countdown lasts up to 10 seconds.
- The edge arrows move the overlay to another corner. **−** hides it until the next warning. The tray also offers a five-minute hide and **Show overlay now**. The session timer keeps counting while the overlay is hidden.
- **×** asks for the parent PIN, ends the current turn, and waits for the next experience. The tray also provides a separate parent-protected **Exit** action for quitting the app.

## Verify

```powershell
.\build.ps1 -Test
```

The full test command also requires Node.js. It covers session timing, the sleep request, parental controls, the overlay, Chrome playback filtering, and the local bridge. The sleep test is simulated. The UI test briefly opens an overlay and saves preview images under `bin\`.

## Make a portable ZIP

```powershell
.\package.ps1
```

The ZIP in `bin\` includes the timer, Chrome bridge, extension, and a **Set Up Chrome** helper for another 64-bit Windows PC.

## License

[MIT](LICENSE)
