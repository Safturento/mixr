# How mixr works

## One direction

```
config (what the user wrote) + world (what Windows reports) -> Planner -> plan -> engine
                                                                          plan -> UI
```

`Planner.Build` is a pure function. It decides which routes run, where each source plays, and which apps leave their own output. The engine makes the streams match the plan. The UI draws the plan and never decides anything itself, so what the window shows is what the engine does.

One engine thread owns all changing state. Device notifications, UI messages and stream failures are queued to it. After each one it reads Windows, plans, and applies the difference. Running that step twice changes nothing.

## Routing rules

- Every route whose conditions hold adds its connections. Routes do not replace each other.
- When two routes send the same source to the same output, the higher route in the list sets level and delay.
- Within a route, a device picked by name beats "Windows default" when both are the same device.
- A route plays on the outputs that are connected and says which ones are missing.
- A connection that would feed an output back into itself is refused, also through a virtual cable.
- A route that cannot take an app's sound claims nothing, so a lower route can still use that output.
- Windows plays an app directly on one output when it can: at 100% and 0 ms, with every other output at least 80 ms later. Then there is no copy there and no quiet device.
- Otherwise an app leaves its own output only when mixr has a working output for it and the quiet device is ready. When anything fails, the app goes back to its own output, because a wrong output is better than silence.

## Moving an app

Capturing one app uses process loopback, which needs no driver. A muted app, or one at zero volume, captures as silence, so mixr cannot mute the original. It sets the app's output to the quiet device instead, the same setting as in the Windows volume mixer, through `IAudioPolicyConfigFactory`. A direct output uses the same setting, with the real output in place of the quiet device.

Windows remembers that setting after both the app and mixr have closed, and it can only be cleared while the app runs. These things keep an app from being stranded:

- `parked.json` records the original setting before each move. Windows keeps the setting per program file, so the journal does too. Two installs of one browser are two entries.
- A guard process waits for mixr to end, for any reason, and puts apps back.
- When an app closed while it was parked, the guard stays and puts it back when it next starts.
- While the journal has entries, Windows starts the guard at sign-in, in case the PC restarted or lost power.
- When Windows refuses a move, mixr undoes it, tries again after 30 seconds, and says so in the window. Routes that only add outputs keep working. When Windows refuses the capture itself, no route can use the app until the next try.

The journal and `engine.lock` belong to the Windows user, not to a config folder. Only one process moves apps at a time.

## Delay and drift

Two devices never run at exactly the same speed. Each connection has a `Lane`: a buffer held at a target fill, the delay plus 25 ms of safety. The output side reads slightly faster or slower to keep the fill at the target. That gives the delay and corrects the drift with one mechanism.

Audio arrives in packets of 10 ms. The fill therefore also counts the time since the last packet. Without that, the delay would jump by 10 ms whenever the clocks of the two devices slide past each other.

A device that always asks for large blocks gets extra fill. One late block does not, because a larger fill is a longer delay.

The device itself also holds some sound, and that amount moves by up to 10 ms over several minutes. `OutputQueue` follows it with the clock of the output, and the lane holds more when the device holds less. Ordinary outputs share one reference, so two outputs with the same delay are heard together.

Each lane measures its real latency with the same clock. The soak test uses that number. Listening is less exact, because Windows mixes a recorded process in 10 ms steps.

All streams use shared mode, so mixr never blocks another app from a device. When another app holds a device exclusively, mixr reports it and tries again every two seconds.

### How soon a copy can be heard

| Part | Time |
| --- | --- |
| Windows hands over the sound of one app | 7 ms before the app itself is heard |
| `Lane` safety | 25 ms |
| Sound the output holds, by its own clock | up to 62 ms, of which mixr's own buffer is 20 ms |

Together, a copy is heard 80 ms after the app. Windows hands over a whole device about 40 ms sooner than one app. Both outputs of the development PC only work in blocks of 10 ms, so smaller buffers would not help. `Timing` holds the result for each kind of source. The planner subtracts it from the delay of each copy, or moves all outputs of the source back when one of them cannot be ready in time.

## Setup and updates

The setup program is the only thing that replaces mixr's files, whether a person runs the wizard or mixr starts it silently for an update.

A running program cannot be replaced, and both mixr and its guard run from `mixr.exe`. Setup therefore sets the event `Local\mixr-quit`. mixr quits as if the person had chosen Quit, which puts apps back. The guard leaves after its current try, also when a closed app is still parked. Any mixr that starts while the event is set leaves at once. Setup then unpacks the new version next to the old one, swaps the two folders, resets the event, and starts the guard and mixr again. A run that breaks off before the swap leaves the old version whole. The journal stays on disk throughout, so the new version finishes what the old one started.

`Updater` reads `update.json` from the latest GitHub release and downloads `mixr-setup.exe` next to it. It checks the SHA-256 from the manifest after the download and again right before it starts the installer. That catches a damaged or half-replaced download. It does not protect against someone who can publish releases in the repository, because the hash comes from the same place.

`UpdatePolicy` decides when an update may interrupt. The rule is a closed window and two minutes without sound in any route. An app that Windows plays directly for a route counts too, because it moves back when mixr stops. An update that did not get its chance goes in the next time mixr starts, before any route runs. That covers a route from a microphone, which never counts as silent.

mixr writes the version to `updates\tried` before it starts setup, and tries each version once by itself. An update that keeps failing can therefore not restart mixr in a loop.

A release that cannot start could not update itself to a fixed one. That is why the workflow lets the setup program install, start and update itself on a clean machine before it publishes.

## Where the design came from

Four designs were built separately from one brief and compared on glanceability, editing, routing rules, engine design, accessibility and room to grow. The patchbay with the pure planner won. From the others it took: a named device beats the default, the guard that waits for closed apps, restoring each Windows role separately, a peak limiter, and leaving mixr itself out of the app list.

Considered and rejected:

- **A virtual audio driver.** It would remove the need for a quiet device, but it needs a signed kernel driver.
- **The first matching route wins.** It makes overrides easy, but adding a route can then silently stop another one.
- **Velopack for setup and updates.** Its setup program has no wizard, and its MSI wizard has no documented way to add a choice such as "Start mixr with Windows". It also ends programs that run from its folder, and the guard is one.
- **Updating at a fixed time or only after asking.** The first can cut off music, and the second leaves updates waiting.
- **Muting the original app.** Windows captures a muted app as silence.
