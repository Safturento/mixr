# mixr

A Windows app that routes sound from apps and microphones to one or more outputs, depending on which devices are connected. It is an early prototype.

A route has three parts:

- **Sources.** Apps, microphones, or everything an output plays.
- **Conditions.** A device is or is not connected, or is or is not the Windows default.
- **Outputs.** Each has its own level and delay. "Windows default" follows whatever Windows uses at the moment, for outputs and inputs.

For example: play Spotify on the office speakers with a 150 ms delay and on the downstairs Bluetooth speakers, only while the Bluetooth speakers are connected.

![The mixr window with a route from Spotify to two outputs](docs/window.png)

## Install

You need Windows 11, WSL with the .NET 10 SDK, and the [.NET 10 desktop runtime](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows.

```bash
scripts/install.sh
```

This builds mixr and copies it to `%LOCALAPPDATA%\Programs\mixr`. Start `mixr.exe` there. To remove mixr, turn off "Start mixr with Windows" in its settings, quit it, and delete that folder and `%LOCALAPPDATA%\mixr`, which holds the config and log.

## Use

1. Open **Settings** and choose a quiet device. See below for what it does. mixr picks it for you when there is only one candidate.
2. Choose **New route**, then add sources, conditions and outputs.
3. Switch the route on.

Closing the window leaves mixr running in the tray. The tray menu switches routes on and off, pauses all of them, and quits. Quitting puts every app back where it played before.

### The quiet device

Windows has no official way to silence an app and still capture its sound. To delay an app or move it, mixr points the app at an output nobody hears and plays a copy where you want it. That output is the quiet device. Any virtual output works, such as the one Voicemeeter or [VB-CABLE](https://vb-audio.com/Cable/) installs.

Voicemeeter plays whatever reaches its device, so close Voicemeeter before you use its device this way. mixr refuses the device while Voicemeeter runs.

A route that only adds outputs ("here and on the Windows default") does not need a quiet device.

## Limits

- Sound that goes through a route arrives about 90 ms late, on top of the delay you set.
- mixr does not change the Windows default. If Windows switches to a Bluetooth speaker when it connects, every app without a route follows it there.
- Windows keeps a separate default for calls. mixr shows and follows the main one only.
- An app that is muted in the Windows volume mixer is silent in its routes too.
- Moving an app uses an interface that Microsoft does not document. A Windows update can break it. mixr then says so in Settings, and routes that only add outputs keep working.

## Develop

`src/Mixr.Core` holds the routing rules and the delay line and runs on any system. `src/Mixr.Windows` is the audio engine, `src/Mixr.App` the window and tray icon, and `ui` the page inside the window. [docs/design.md](docs/design.md) explains how they fit together.

| Command | What it does |
| --- | --- |
| `dotnet test tests/Mixr.Core.Tests` | Tests the routing rules and the delay line. |
| `dotnet run --project tools/Mixr.Sim` | Serves the UI at http://localhost:5180 with a pretend PC. Add `?scene=held` or another scene from `tools/Mixr.Sim/PretendPc.cs`. |
| `cd tests/ui && npm install && npm test` | Drives the UI in Chrome against the simulator. |
| `scripts/live-test.sh "Focusrite" "VoiceMeeter Input"` | Checks the engine on real devices with clicks too quiet to hear. The names are parts of an output's name and of a quiet device's name. |
