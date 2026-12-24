# mixr

A Windows app that routes sound from apps and microphones to one or more outputs, depending on which devices are connected. It is an early prototype.

A route has three parts:

- **Sources.** Apps, microphones, or everything an output plays.
- **Conditions.** A device is or is not connected, or is or is not the Windows default.
- **Outputs.** Each has its own level and delay. "Windows default" follows whatever Windows uses at the moment, for outputs and inputs.

For example: play Spotify on the office speakers with a 150 ms delay and on the downstairs Bluetooth speakers, only while the Bluetooth speakers are connected.

![The mixr window with a route from Spotify to two outputs](docs/window.png)

## Install

You need Windows 11. Nothing else has to be installed first, and no administrator rights are needed.

1. Download [mixr-setup.exe](https://github.com/Safturento/mixr/releases/latest/download/mixr-setup.exe).
2. Open it and follow the wizard. Windows may say that it protected your PC, because the file is not signed. Choose **More info**, then **Run anyway**.

The wizard asks for a folder and whether mixr starts with Windows.

### Updates

mixr updates itself. It looks for a new version when it starts and every hour, and downloads it in the background. It installs the update when its window is closed and no route has played for two minutes, or else the next time it starts. Routes stop for a few seconds while it restarts.

**Settings** shows the version and has an **Install now** button when an update is ready. If an update does not install, mixr says so there and does not try that version again by itself. `%LOCALAPPDATA%\mixr\update.log` says what went wrong.

### Remove mixr

Remove it in Windows settings, under **Apps**, **Installed apps**. If an app that mixr moved is closed at that moment, the uninstaller names it and offers to wait, because Windows can only put an app back while that app is open. Your routes stay in `%LOCALAPPDATA%\mixr\config.json` in case you come back. Delete that folder to remove them too.

## Use

1. Choose **New route**, then add sources, conditions and outputs.
2. Switch the route on.
3. If the route says it needs a quiet device, choose one in **Settings**. See below for what it does. mixr picks it for you when there is only one candidate.

Closing the window leaves mixr running in the tray. The tray menu switches routes on and off, pauses all of them, and quits. Quitting puts every app back where it played before. An app that is closed at that moment is put back when it next opens, also after a restart of the PC.

### Delay

The delay you set is what you hear, measured from the moment the app itself would be heard.

Windows needs 80 ms to hand over the sound of an app and play a copy of it. Whether you notice that depends on the route:

- One output at 100% and 0 ms, and the others at 80 ms or more: Windows plays the app on the first output directly. Nothing is late.
- Every output at 80 ms or more: the copies are ready in time. Nothing is late.
- Anything else, such as two outputs at 0 ms: all outputs move back by the same amount, at most 80 ms, so they still match each other. The window shows the real delay of each one.
- An app that also plays on its own output: its copies are heard after 80 ms or after their delay, whichever is longer. mixr cannot change the level or delay on that output, so setting one there switches the route to "only on the outputs here".

A copy of a whole device takes 45 ms, and a microphone 90 ms.

### The quiet device

Windows has no official way to silence an app and still capture its sound. When no output can play an app directly, mixr points the app at an output nobody hears and plays copies where you want them. That output is the quiet device. Any virtual output works, such as the one Voicemeeter or [VB-CABLE](https://vb-audio.com/Cable/) installs.

Voicemeeter plays whatever reaches its device, so close Voicemeeter before you use its device this way. mixr refuses the device while Voicemeeter runs.

A route that plays the app directly on one output does not need a quiet device. Neither does one that only adds outputs ("here and on the Windows default").

## Limits

- A copy cannot be heard sooner than 80 ms after the app itself. See [Delay](#delay).
- Bluetooth speakers add their own delay, which Windows does not report. Delay the other outputs until they match.
- mixr does not change the Windows default. If Windows switches to a Bluetooth speaker when it connects, every app without a route follows it there.
- Windows keeps a separate default for calls. mixr shows and follows the main one only.
- An app that is muted in the Windows volume mixer is silent in its routes too.
- Moving an app uses an interface that Microsoft does not document. A Windows update can break it. mixr then says so in Settings, and routes that only add outputs keep working.

## Develop

`src/Mixr.Core` holds the routing rules and the delay line and runs on any system. `src/Mixr.Windows` is the audio engine, `src/Mixr.App` the window and tray icon, `ui` the page inside the window, and `installer` the setup wizard. [docs/design.md](docs/design.md) explains how they fit together.

You need WSL with the .NET 10 SDK, and the [.NET 10 desktop runtime](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows.

| Command | What it does |
| --- | --- |
| `scripts/install.sh` | Builds mixr and copies it to `%LOCALAPPDATA%\Programs\mixr-dev`. This copy never updates itself. Quit an installed mixr before you start it. |
| `dotnet test tests/Mixr.Core.Tests` | Tests the routing rules and the delay line. |
| `dotnet run --project tools/Mixr.Sim` | Serves the UI at http://localhost:5180 with a pretend PC. Add `?scene=held` or another scene from `tools/Mixr.Sim/PretendPc.cs`. |
| `cd tests/ui && npm install && npm test` | Drives the UI in Chrome against the simulator. |
| `scripts/live-test.sh "Focusrite" "VoiceMeeter Input"` | Checks the engine on real devices with clicks too quiet to hear. The names are parts of an output's name and of a quiet device's name. Quit mixr first. |
| `scripts/live-test.sh soak "Focusrite" "VoiceMeeter Input" 30` | Watches the delay between two outputs and the memory use for 30 minutes. |
| `scripts/build-installer.ps1 -Version 0.1.0` | Builds the setup program. Run it on Windows with the .NET 10 SDK and Inno Setup 6.7. |

### Releases

Every merge to `main` starts a release, and installed copies download it within about an hour. When several merges come at once, GitHub may skip the ones in between. The last one contains them all. A merge that changes only Markdown files or `docs` does not.

`.github/workflows/build.yml` runs the tests, builds the setup program, and then installs, updates and removes that exact file on a clean Windows machine. It publishes only when all of that passes. Pull requests run the same checks without the release. The version is `0.1.` plus the run number of the workflow.

To undo a bad release, merge a revert. Installed copies only move to a higher version, so deleting a release does not take them back.
