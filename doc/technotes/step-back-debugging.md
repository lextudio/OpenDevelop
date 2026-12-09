# Step back and time-travel debugging: survey and decision

Status: **not planned.** None of the approaches below is general and mature enough for a .NET debug
adapter today. This note records what was looked at, so the question need not be researched again.

SharpDbg currently advertises `SupportsStepBack = false`
(`sharpdbg/src/SharpDbg.Application/DebugAdapter.cs`), and OpenDevelop offers no reverse execution.
The DAP `stepBack` and `reverseContinue` requests exist in the protocol, so a recorder could be
exposed through them later without a protocol change.

## Approaches surveyed

### 1. Application-level event sourcing (a MAUI time-travel debugger article)

An article by Jorge Perales Diaz, "Building a Time-Travel Debugger for .NET MAUI Applications"
(shaunebu.com, 8 December), describes a pattern, not a runtime feature. The ".NET 11" tag only names the
platform of its sample.

- State is immutable (C# records); every user action is an event; a pure reducer
  `(state, event) -> state` computes the next state.
- A store keeps sequence-numbered snapshots (`Sequence`, event, previous and current state), a bounded
  history, and a checkpoint every N events so a replay starts from the nearest checkpoint.
- Replay re-runs the reducer over recorded events; it never re-runs the original code, so it must not
  repeat side effects (payments, HTTP calls).
- Session export needs a schema version and an event-type allowlist, and must not deserialize
  arbitrary types from untrusted files.

Verdict: needs the application to be written this way, and does not rewind the CLR stack or memory. It
is a design pattern for app authors, not something a debugger can apply to an existing program. Only
the ideas of sequence-numbered logs and checkpoints transfer.

### 2. Debugger-level call recording (Passenger)

[Passenger](https://github.com/Zaneris/passenger) is an open-source C#/.NET IDE with its own debugger.
Its "step back debugging" records the calls of the program's own code, so that from a stop the user can
step back to an earlier call and read the values it had (issues #2084, #2488, #2683, #2700).

- Current mechanism: a debugger breakpoint on each method of the user's code, about 1 ms per call.
- Planned mechanism: a recorder inside the debuggee that copies calls into a ring buffer without
  stopping the program, so that a game keeps its frame rate.
- Known gaps: in a main loop, step back can skip whole iterations; a call made by library code can be
  shown at the method's first line instead of the calling line.

Verdict: the closest fit for a managed debug adapter and needs no cooperation from the application, but
it records calls and values rather than rewinding the process, the breakpoint version is slow, and the
in-process version is only a plan. It would need a recorder agent in the debuggee, like SharpDbg's
Android agent.

### 3. Record and replay of the whole process (rr, Pernosco, TTD)

- **rr** (originated at Mozilla for Firefox) records the user-space execution of a process group,
  without kernel changes or a VM. It records the results of system calls and the few non-deterministic
  inputs (scheduling, some CPU instructions) through ptrace, and reproduces them exactly on replay, with
  reverse execution through gdb. Linux only; needs an Intel CPU (Nehalem or later), and some AMD Zen
  and AArch64 chips. It works on machine instructions and knows nothing about the CLR or the JIT.
- **Pernosco** is a commercial service for "omniscient" debugging of rr traces, started by rr's
  developers. Its internals were not examined.
- **WinDbg Time Travel Debugging (TTD)** records a Windows process and replays it at instruction level
  in WinDbg Preview. Windows only, and not exposed through DAP.
- **TARDIS** is a research debugger inside a modified CLR, reporting about 7% overhead. A prototype,
  not a shipped feature.

Verdict: the most general technique, but tied to one OS and architecture, working below the managed
runtime, and unavailable as a library. No time-travel feature was found in .NET 11 itself.

## Comparison

| Approach | Records | Application changes | Platform | Maturity for us |
|---|---|---|---|---|
| Event sourcing | App state events | Required | Any | A pattern only |
| Passenger | Calls and values of user code | None | Any .NET it debugs | One IDE; slow or planned |
| rr / Pernosco | Syscalls and non-determinism | None | Linux, some CPUs | Mature, but native and Linux only |
| WinDbg TTD | Whole process | None | Windows | Mature, not DAP, not embeddable |
| TARDIS | Managed execution | None | Modified CLR | Research prototype |

## If this is revisited

- Prefer a managed-layer recorder: an in-debuggee agent writing method entries and arguments (and
  selected locals) to a bounded ring buffer, read by the adapter and exposed through `stepBack` and
  `reverseContinue`. Avoid per-method breakpoints, which Passenger found too slow.
- Borrow from rr only the principle: record the non-deterministic inputs, not the whole state. For
  evaluation during replay, make sure no side-effecting expression is run against recorded history.
- Borrow from the event-sourcing article only the log shape: a sequence number per entry (not a
  timestamp), a bounded history, and periodic checkpoints.
- Treat any exported session as untrusted input.

## Sources

- <https://shaunebu.com/Details/a2278249-b676-4cc3-83c2-e54c423173ba>
- <https://github.com/Zaneris/passenger>
- <https://firefox-source-docs.mozilla.org/contributing/debugging/debugging_firefox_with_rr.html>
- <https://ar5iv.labs.arxiv.org/html/1705.05937> (rr: Engineering Record And Replay For Deployability)
- <https://devblogs.microsoft.com/dotnet/debugging-net-apps-with-time-travel-debugging-ttd/>
- <https://earlbarr.com/publications/tardis.pdf>
