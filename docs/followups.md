# Followups

A queue between "noticed it" and "decided what to do about it." Items might become Jira tickets, get fixed inline during related work, or be explicitly abandoned. Triage periodically.

Format: see `~/.claude/conventions/followups.md`.

## Contents

- [Active](#active)
  - [2026-12-23 — Stop a new Bluetooth default from moving every app](#2026-12-23--stop-a-new-bluetooth-default-from-moving-every-app)
  - [2026-12-23 — Show and use the default for calls](#2026-12-23--show-and-use-the-default-for-calls)
  - [2026-12-23 — Try the cases the prototype could not test](#2026-12-23--try-the-cases-the-prototype-could-not-test)
  - [2026-12-23 — Lower the added latency](#2026-12-23--lower-the-added-latency)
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

**What:** Routed sound arrives about 90 ms late before any chosen delay. That does not matter for music, but it does for games, video and hearing your own microphone.

**Why noticed:** Measured in the live test. The parts are the app's own output buffer, the 30 ms safety fill, and the 30 ms output buffer. A restart can also shift the result by about 10 ms.

**Anchors:** `src/Mixr.Core/Dsp/Lane.cs` (`SafetyMs`), `src/Mixr.Windows/Streams/RenderStream.cs` (`MinimumBuffer`).

**What's been considered:** Smaller buffers risk dropouts when the PC is busy. The prototype favors no dropouts.

**Shape of work:** Measure dropouts at smaller sizes, then maybe a "low latency" choice for each route.

## Resolved

## Abandoned
