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

**What:** A copy of an app is heard at least 80 ms after the app itself. That is exact and harmless when the chosen delay is longer. It still shows when two outputs should play at 0 ms, when a level below 100% needs a copy, and for microphones (90 ms).

**Why noticed:** The owner asked to get rid of the first version's 100 ms. Playing directly removed it for most routes, and this is what is left.

**Anchors:** `src/Mixr.Core/Routing/Timing.cs`, `src/Mixr.Core/Dsp/Lane.cs` (`SafetyMs`), `src/Mixr.Windows/Streams/RenderStream.cs` (`PeriodsToHold`), `src/Mixr.Windows/Streams/CaptureStream.cs`.

**What's been considered:** The Focusrite and VoiceMeeter drivers only allow 10 ms blocks in shared mode, so the low latency mode of `IAudioClient3` changes nothing. Windows hands over a whole device about 40 ms sooner than one app. Capturing the quiet device itself would save that, but only while a single app is parked there.

**Shape of work:** Capture the quiet device when exactly one app is parked on it, and go back to capturing the app when a second one arrives. Measure dropouts again.

**Open questions:** Is a level below 100% common? Windows' own volume for the app could set it on a direct output, but the copies would become quieter too.

### 2026-12-23 — Refuse loops through cables that share a driver name

**What:** mixr refuses a route that feeds a virtual cable back into itself only when the cable has exactly one output and one input with the same driver name. With a driver that installs several, mixr treats the input as a normal microphone and allows the loop.

**Why noticed:** The Codex review of the prototype. The PC it was built on has one Voicemeeter pair, which is recognized.

**Anchors:** `src/Mixr.Core/Routing/DeviceNames.cs` (`CableSource`), `src/Mixr.Core/Routing/Planner.cs` (`HeardDevice`).

**What's been considered:** Treat such an input as carrying every output of that driver. That is safe but refuses some routes that would work.

**Shape of work:** Small change in `DeviceNames` and `Feeds`, with planner tests.

## Resolved

## Abandoned
