# Mobile debugging: status and remaining work

**Status: work in progress, updated 2026-11-05.** iOS Simulator debugging works in the IDE for the tested
.NET 11 CoreCLR configuration. Physical iOS devices work on a USB cable and over Wi-Fi (tested on one iPad, December 2026). Android debugging works end to end on an API 35 ARM64 emulator with the
NativeAOT agent hosted on SharpDbg's own MIT `SharpDbg.DapProtocol`, restored from the published agent
package. Other ABIs, physical Android devices, CI/release packaging and several failure paths are not yet
exercised.

This note is the current status for mobile debugging. The experiments and
historical implementation details are in [uno-mobile-designer.md, sections 4c
and 4d](uno-mobile-designer.md#4c-ios-simulator-debugging-on-net-11-coreclr-spike-2026-11-04-breakpoint-hit).
Some statements in those sections describe earlier spikes and precede the work
below.

## Scope and architecture

The tested mobile runtime is .NET 11 CoreCLR. Mono is not covered. This is a C# NativeAOT agent, not a C++ debugger agent. DAP is the
transport between the IDE and the device-side debugger; SharpDbg and ICorDebug
perform the actual managed debugging in the target process.

```text
iOS simulator:  OpenDevelop -> host SharpDbg -> dbgshim/ICorDebug -> app
iOS device:     OpenDevelop -> usbmuxd or CoreDevice tunnel -> target-side DAP -> SharpDbg/ICorDebug -> app
Android:        OpenDevelop -> adb forward -> target-side DAP -> SharpDbg/ICorDebug -> app
```

On the iOS Simulator, OpenDevelop launches the app stopped, supplies the app
container's `tmp` directory to the host-side adapter, and attaches using
retargeted copies of the target runtime's simulator DBI/DAC libraries. The
implementation and device-selection details are in section 4c of the linked
note. Physical devices have [a section of their own](#physical-ios-devices).

On Android, a C# NativeAOT shared library is loaded into the app as a CoreCLR
profiler and hosts SharpDbg in its own NativeAOT runtime. A session token and
port are placed in app-private storage, and the host connects to device
loopback through an `adb forward`. The startup gate lets the adapter attach and
bind startup breakpoints before application code runs. The implementation uses
Silhouette's profiler callbacks and a C# class factory with the correct native
`int` ABI for `IClassFactory.LockServer`.

## Physical iOS devices

The app is no process of the Mac there, so the way is Android's: a NativeAOT agent (`SharpDbg.IosAgent`, which shares its DAP server
with the Android agent) runs inside the app.

- **Choice.** Debug > iOS Device and the launch-target drop-down list the paired devices that `devicectl` knows beside the simulators; a dot marks
  a connected one. The choice is stored with the project. "Automatic" always means a simulator, and a chosen device that is not
  connected is an error, never replaced by another one. The menu is built from what was known, and asks again each time it opens.
- **Drop-down.** It also shows for a project with one target framework and no launch profile when that platform has a device source
  (`LaunchTargetDeviceSources`); no profile is offered there. The button names the device Start uses.
- **Build.** `dotnet build -r ios-arm64` with an MSBuild import that adds the agent as a dynamic library to publish. The iOS SDK then puts it into
  the bundle and signs it with the app, so OpenDevelop handles no certificate. The project's own signing must work: a
  developer identity and a provisioning profile that covers its bundle ID (a first run from Xcode makes one).
- **Launch.** `devicectl device process launch --console` starts the app with `CORECLR_PROFILER` naming the agent, which the runtime therefore loads before
  managed code. The variables go through devicectl's own environment (`DEVICECTL_CHILD_*`), because a command line would show the session token to every
  user of the Mac. The app's output reaches the Debug pad. SIGTERM to devicectl ends the app with it; SIGKILL leaves it running.
- **Connection.** On a cable the agent listens on the device's loopback only, and `UsbMux` reaches the port through macOS's usbmuxd. Without one it
  listens on the device's address in the encrypted tunnel that CoreDevice keeps between the Mac and a paired device, and nowhere else
  (`OD_IOS_DEBUG_ADDRESS`). That tunnel closes some seconds after its last use and the next one has another address, so the IDE asks for it
  (`devicectl device info details`) right before the launch, which then keeps it open. A loopback listener of the IDE joins either to the debug session. The app waits up to 15 seconds for it, because iOS ends an app that takes too long to launch.
- **ICorDebug.** mscordbi looks for the DAC beside itself, but iOS wants each native library in a framework of its own; the agent finds the DAC and
  passes its path to `CoreCLRCreateCordbObject3` (without it, attaching fails with 0x80131C3C).
- **Package.** `LeXtudio.SharpDbg.IosAgent`, from the sharpdbg workflow `publish-opendevelop-ios-agent.yml`. It needs a macOS runner and therefore only
  runs when started by hand. `SharpDbgIosAgentVersion` pins it here; while that is empty the add-in ships without the agent, and only starting without
  debugging works. The agent is copied to macOS outputs only.
- **Test.** `IosApp_DebugsOnAPhysicalDevice_AndStoppingEndsTheApp` replaces the app with the bundle ID in `OD_IOS_DEVICE_BUNDLE_ID` on the connected device, and
  skips without that variable.

## Verified results

- **iOS:** on macOS ARM64, F5 on a .NET 11 Uno iOS Simulator app hit a
  `MainPage` constructor breakpoint; the stack resolved and Stop terminated the
  app. The plain iOS integration test also hit a `FinishedLaunching` breakpoint.
- **iOS device:** on an iPad (iOS 17.7.11, USB), F5 from the IDE hit a `FinishedLaunching` breakpoint, showed the locals, and Stop ended the app. Starting without debugging works too.
  Driving the agent directly also covered evaluation with method calls and assignment, stepping over, in and out, pausing, and binding a
  breakpoint that is added while the app runs.
- **Android agent:** on macOS ARM64 with an API 35 ARM64 emulator,
  .NET SDK `11.0.100-rc.3.26522.148`, and Android workload
  `37.2.0-rc.2.84`, `AndroidDebuggingIntegrationTests.AndroidApp_F5StopsStepsEvaluatesAndStopsCleanly`
  passed (1/1, no skips). It selected the adb serial through the IDE, built a
  project using custom output directories, hit the startup breakpoint, stepped,
  evaluated `answer + 1` to `124`, and stopped. The agent is built for
  `android-arm64` by the SharpDbg package workflow, with no GitHub token needed in
  the environment. This replaced an earlier locally written target-side DAP server.
- A separate Android device experiment exercised exception filter
  configuration and a conditional breakpoint. The agent was built for
  `android-arm64`, `android-x64`, and `android-arm`; only ARM64 has been
  exercised end to end on a device/emulator. Android NativeAOT and the .NET 11
  workload used here are experimental/pre-release.
- The fork's protocol smoke test passed on macOS ARM64 and on the Android ARM64
  emulator for initialization, attach with a UTF-8 extension property, a
  stopped event, breakpoints, variables, evaluation, threads, stack frames,
  scopes, stepping, invalid input, and a raw JSON extension request. Its Android
  test uses a small temporary native loader to invoke the C# test library; it is
  not shipped as an agent. These are DAP protocol tests with test handlers, not
  an actual CLR debugging session.
- Fork regression suites: DAP 446 passed and 1 skipped; JSON-RPC 159 passed and
  9 skipped. The package consumer was also published and run as Linux NativeAOT
  in the fork's publishing runs.

## DAP protocol implementation

The desktop adapter and the Android agent both use SharpDbg's own
`SharpDbg.DapProtocol`: a MIT implementation generated from the official
`debugAdapterProtocol.json`, with a source-generated JSON context so it works
under NativeAOT. It replaced lextudio's fork of `OmniSharp.Extensions.DebugAdapter`
(the five `OmniSharp.Extensions.*` packages from
[lextudio/csharp-language-server-protocol](https://github.com/lextudio/csharp-language-server-protocol)).
That fork needed `buildTransitive` targets to preserve reflection metadata for
DryIoc and handler discovery, and an earlier revision failed under NativeAOT on
argument-less requests (`JsonSerializerIsReflectionDisabled`); `SharpDbg.DapProtocol`
has neither problem.

The migration removed the fork from the adapter and agent closures, so
`Directory.Packages.props` no longer defines `LextudioDapForkVersion`, the local
feed no longer carries the five packages, and `iac/pack-opendevelop-android-agent.ps1`
no longer needs a DAP fork feed. The Android transport test
(`SharpDbg.AndroidAgent.Tests`) drives the new implementation over a TCP stream and
passes 5/5, including token/attach gating, sanitized error text, exception filter
capabilities and 0/1-based line handling.

Neither the Android agent nor the desktop SharpDbg adapter references Microsoft's
`Microsoft.VisualStudio.Shared.VSCodeDebugProtocol`. That package remains only in the
adapter's test project, as its DAP client, and is not part of any payload. See
[licensing-audit.md](licensing-audit.md). No decompiled `clrdbg` or `ICorDebugSharp`
source was imported.

## Remaining work

1. Failure paths now covered by tests (all pass): a wrong session token is refused by the agent
   (`SharpDbg.AndroidAgent.Tests`) and reported by the IDE without sending `configurationDone`
   (`RemoteDapSessionTests`); cancellation while launching cleans up everything the session owns, and
   cancellation before anything is owned leaves the device untouched; a repeated session starts from a clean
   state; a second concurrent session is refused without disturbing the first; device selection never guesses
   or falls back (`AndroidDebugSupportTests`, fake `adb`). The integration journey stops and starts the app
   twice and checks that no `mDebugApp` setting or new `adb forward` is left (forwards that were already there
   are left alone). Still open: locals/watch panes, exception-filter configuration from the IDE, cancellation
   while MSBuild runs, selecting between two real devices, and a physical device.
2. The `x86_64` and `armeabi-v7a` agents build and pass the ELF/notice verification but have not run on a
   device. NativeAOT trimming warnings and reflection-dependent features need targeted coverage.
3. The agents and their SPDX/notices are published once by the `sharpdbg` repository's
   `publish-opendevelop-packages.yml`; OpenDevelop restores `LeXtudio.SharpDbg.AndroidAgent`, verifies
   the three ABIs after its build, and the debugging journeys run in the `mobile-android` and
   `mobile-ios` lanes of `.github/workflows/ci.yml` (see [`ci-test-plan.md`](ci-test-plan.md),
   "Device journeys"). The release packaged-app check still has no Android device, so it covers the
   agent's files and metadata only. The lanes start `observe` with `allowAllFailures`, so read their
   per-entry results rather than their colour: a journey whose device or workload was missing skips and
   still reports a passing total.
4. Remove or replace the desktop adapter's Microsoft debug-protocol dependency, if the product migrates.
5. Physical iOS devices: only an iPad with iOS 17.7 on a cable and over Wi-Fi was tested. Not tested: an iPhone, newer iOS versions, and Release builds.
   Not supported: attaching to an app that already runs.

Android startup temporarily sets the system's debug-app setting to avoid a startup ANR while waiting for
attach. The code refuses to overwrite an existing setting and cleans up its own. A freshly booted device has
no `mDebugApp` line in `dumpsys activity processes` until one is set; a complete dump (`mProcessesReady=true`)
without that line means "unset", while an incomplete dump is an error. Verify cancellation and cleanup on the
target devices rather than assuming this covers every Android version.
