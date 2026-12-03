# Roblox Session Timer

A Windows desktop timer originally built for the Microsoft Store edition of Roblox. It uses the Roblox process’s local UDP socket count to estimate whether an experience is open. The detection rule was tested on one PC and can vary across Roblox builds and experiences.

## Build and run

From Windows PowerShell on 64-bit Windows, run:

```powershell
.\build.ps1
```

The executable is `bin\Roblox Session Timer.exe`. Open it and set a parent PIN on the first launch. The app stores the hashed PIN, overlay preferences, and event log under `%LOCALAPPDATA%\RobloxTimerMvp`. The tray menu includes an optional **Start with Windows** setting.

## Timer behavior

- Each detected entry into an experience gets a 30-second loading grace. The timer then counts down from 60 minutes of play. Returning to Roblox Home pauses it. A five-minute break resets the session.
- The overlay warns at 10 and 5 minutes remaining, at time’s up, and at 5 and 9 minutes over. The final 10-second countdown ends with a Windows sleep request.
- The edge arrows move the overlay to another corner. **−** hides it until the next warning. The tray also offers a five-minute hide and **Show overlay now**. The session timer keeps counting while the overlay is hidden.
- **×** asks for the parent PIN, ends the current turn, and waits for the next experience. The tray also provides a separate parent-protected **Exit** action for quitting the app.

## Verify

```powershell
.\build.ps1 -Test
```

The tests cover session timing, the sleep request, parental controls, overlay positioning, and the window buttons. They simulate sleep. The UI test briefly opens an overlay and saves preview images under `bin\`.
