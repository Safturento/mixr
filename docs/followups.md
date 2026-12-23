# Followups

A queue between "noticed it" and "decided what to do about it." Items might become Jira tickets, get fixed inline during related work, or be explicitly abandoned. Triage periodically.

Format: see `~/.claude/conventions/followups.md`.

## Contents

- [Active](#active)
  - [2026-12-23 — Stop a new Bluetooth default from moving every app](#2026-12-23--stop-a-new-bluetooth-default-from-moving-every-app)
  - [2026-12-23 — Show and use the default for calls](#2026-12-23--show-and-use-the-default-for-calls)
  - [2026-12-23 — Try the cases the prototype could not test](#2026-12-23--try-the-cases-the-prototype-could-not-test)
  - [2026-12-23 — Lower the added latency](#2026-12-23--lower-the-added-latency)
  - [2026-12-23 — Refuse loops through cables that share a driver name](#2026-12-23--refuse-loops-through-cables-that-share-a-driver-name)
  - [2026-12-23 — Hold the delay by the clock of the output](#2026-12-23--hold-the-delay-by-the-clock-of-the-output)
- [Resolved](#resolved)
- [Abandoned](#abandoned)

## Active

### 2026-12-23 — Stop a new Bluetooth default from moving every app

**What:** Windows can make a Bluetooth speaker the default output when it connects. Every app without a route then plays there. mixr should be able to keep or set the Windows default.

**Why noticed:** Gemini raised it while judging the four prototype designs. The first use case is Spotify, and only Spotify, on the downstairs Edifier speakers. If Windows switches its default to the Edifier, other sounds go downstairs too.

**Anchors:** `src/Mixr.Core/Routing/World.cs` (`DefaultOut`), `src/Mixr.Windows/AppOutputPolicy.cs`, README "Limits".

**What's been considered:** Setting the default needs another undocumented interface (`IPolicyConfig`). The prototype never changes a Windows default, so that it cannot leave the PC in a worse state.

**Shape of work:** A setting such as "keep the default on X while it is connected", plus a way to put the old default back.

**Open questions:** Does the Edifier take over as default on this PC? Should it be a global setting or part of a route?

### 2026-12-23 — Show and use the default for calls

**What:** Windows has a second default output and input for calls. mixr only reads the main one.

**Why noticed:** The development PC had Focusrite as its default output and VoiceMeeter Input as its default for calls. Once Voicemeeter is gone, call apps that follow that default go silent, and mixr does not show it.

**Anchors:** `src/Mixr.Windows/WindowsReader.cs` (`DefaultOf`, `Role.Multimedia`).

**Shape of work:** Add the second default to `World`, show it on the device, and offer "Windows default for calls" as a choice.

### 2026-12-23 — Try the cases the prototype could not test

**What:** Some paths are written and tested in the simulator, but not on real hardware: another app holding a device exclusively, a real Bluetooth output, a microphone as a source, and the quiet device with Voicemeeter closed.

**Why noticed:** Testing them would have interrupted the sound on the PC during the build, or needed a device that was not connected.

**Anchors:** `tests/Mixr.LiveTest/Program.cs`, `src/Mixr.Windows/Hresults.cs`, `src/Mixr.Windows/Streams/CaptureStream.cs`.

**Shape of work:** An hour of testing with the devices connected and Voicemeeter closed. Add live checks where they can run unattended.

### 2026-12-23 — Lower the added latency

**What:** Routed sound arrives about 100 ms late before any chosen delay. That does not matter for music, but it does for games, video and hearing your own microphone.

**Why noticed:** Measured in the live test. The parts are the app's own output buffer, the 35 ms safety fill, and the 30 ms output buffer.

**Anchors:** `src/Mixr.Core/Dsp/Lane.cs` (`SafetyMs`), `src/Mixr.Windows/Streams/RenderStream.cs` (`MinimumBuffer`).

**What's been considered:** Smaller buffers risk dropouts when the PC is busy. The prototype favors no dropouts.

**Shape of work:** Measure dropouts at smaller sizes, then maybe a "low latency" choice for each route.

### 2026-12-23 — Refuse loops through cables that share a driver name

**What:** mixr refuses a route that feeds a virtual cable back into itself only when the cable has exactly one output and one input with the same driver name. With a driver that installs several, mixr treats the input as a normal microphone and allows the loop.

**Why noticed:** The Codex review of the prototype. The PC it was built on has one Voicemeeter pair, which is recognized.

**Anchors:** `src/Mixr.Core/Routing/DeviceNames.cs` (`CableSource`), `src/Mixr.Core/Routing/Planner.cs` (`HeardDevice`).

**What's been considered:** Treat such an input as carrying every output of that driver. That is safe but refuses some routes that would work.

**Shape of work:** Small change in `DeviceNames` and `Feeds`, with planner tests.

### 2026-12-23 — Hold the delay by the clock of the output

**What:** The delay between two outputs moves by about 5 ms up and down over several minutes. It does not grow.

**Why noticed:** The 30-minute live test showed gaps of 145 to 156 ms with 150 ms chosen. That is too little to hear between two rooms. Two speakers in one room could sound slightly different over time.

**Anchors:** `src/Mixr.Core/Dsp/Lane.cs` (`MixInto`, `MeasureLatency`), `src/Mixr.Windows/Streams/RenderStream.cs`.

**What's been considered:** The likely cause, not proven: a lane holds its own fill steady, but the amount already queued in the device differs with the moment Windows asks for more. The two slide past each other slowly.

**Shape of work:** Steer the lane by the measured latency instead of its fill. Outputs with the same delay would then also line up with each other, as far as Windows knows their latency.

**Open questions:** What fixed latency fits a Bluetooth output, which queues much more?

## Resolved

## Abandoned
