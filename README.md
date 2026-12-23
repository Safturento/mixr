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

This builds mixr and copies it to `%LOCALAPPDATA%\Programs\mixr`. Start `mixr.exe` there.

To remove mixr:

1. Turn off **Start mixr with Windows** in its settings, open every app that has a route, and quit mixr from the tray. Windows can only put an app back while that app is open.
2. Check that `%LOCALAPPDATA%\mixr\parked.json` contains `[]`. Anything else in there is an app that mixr still has to put back.
3. Delete `%LOCALAPPDATA%\Programs\mixr` and `%LOCALAPPDATA%\mixr`.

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
- An app that also plays on its own output: its copies are heard after 80 ms or after their delay, whichever is longer.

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

`src/Mixr.Core` holds the routing rules and the delay line and runs on any system. `src/Mixr.Windows` is the audio engine, `src/Mixr.App` the window and tray icon, and `ui` the page inside the window. [docs/design.md](docs/design.md) explains how they fit together.

| Command | What it does |
| --- | --- |
| `dotnet test tests/Mixr.Core.Tests` | Tests the routing rules and the delay line. |
| `dotnet run --project tools/Mixr.Sim` | Serves the UI at http://localhost:5180 with a pretend PC. Add `?scene=held` or another scene from `tools/Mixr.Sim/PretendPc.cs`. |
| `cd tests/ui && npm install && npm test` | Drives the UI in Chrome against the simulator. |
| `scripts/live-test.sh "Focusrite" "VoiceMeeter Input"` | Checks the engine on real devices with clicks too quiet to hear. The names are parts of an output's name and of a quiet device's name. Quit mixr first. |
| `scripts/live-test.sh soak "Focusrite" "VoiceMeeter Input" 30` | Watches the delay between two outputs and the memory use for 30 minutes. |
