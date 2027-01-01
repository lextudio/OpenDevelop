# OpenDevelop agent guide

Keep this file concise and operational. Read the referenced technote only when the task needs it.

## Working rules

- Make small, verified changes; preserve unrelated user changes.
- **Never open a new GitHub issue** (`gh issue create`, the API, or any other route) in this repository
  or any sibling repository. Report findings and follow-ups in the conversation; the user decides
  whether an issue is filed. Commenting on, closing, reopening or relabelling an existing issue also needs
  the user's explicit instruction. Permission covers only the issue the user named: a general remark such as
  "defects go to GitHub Issues" describes how the project works and is not permission to file one.
- Run relevant maintained tests yourself. Test failures caused by the change block it.
- **Keep `master` one straight line.** A finished feature branch is rebased onto the current `master` (`git fetch`, then
  `git rebase origin/master`, or local `master` when that is ahead), and `master` takes it by fast-forward only
  (`git merge --ff-only <branch>`). Never create a merge commit on `master`, also not to bring `origin/master` into a local
  `master` that has unpushed commits: rebase those commits (`git pull --rebase`). Before a push,
  `git log --merges origin/master..master` must print nothing. Build and run the relevant tests again after a rebase that
  had conflicts. Pushed history is never rewritten without the user's explicit instruction.
- **Keep the two SDK roles distinct.** The SDK fixed when the IDE starts exists only to host the
  OpenDevelop process and its in-process project services. A project build, restore, designer build
  or task host must use only the SDK explicitly selected in **Tools > Options > .NET SDK**; if Options
  has no selection, it may fall back only to that already-fixed startup SDK. Do not proactively scan,
  rank, or substitute other installed SDKs as a build fallback. Never let inherited `DOTNET_ROOT`,
  `DOTNET_HOST_PATH`, `MSBuildSDKsPath`, or a startup MSBuild path silently override the Options SDK.
  On macOS, use the selected SDK's own `dotnet` consistently for a build; do not splice a Homebrew
  SDK path into another SDK environment. Mixing roots can create false `MSB4018`/`MSB4216` task-host
  and asset-cache failures.
  On Windows the same page says which **program** builds: the .NET CLI (default) or the `MSBuild.exe` of Visual Studio
  (`VisualStudioBuildTools`), which then gets the SDK of Options through its resolver's variables. Start every `dotnet` command
  that MSBuild runs (build, restore, publish, clean, msbuild) through `VisualStudioBuildTools.GetProgram`.
  The one exception is a C++ project (`.vcxproj`, Windows only): it is always evaluated with the targets of the C++ build
  tools and built with their own `MSBuild.exe`, not with the SDK of Options. So are the projects that reference one,
  directly or through others. Which Visual Studio that is, comes from the same page: the newest that `vswhere` finds, or the
  one the user selected; a selected one that is gone is an error and is never replaced by another.
- **Never use Homebrew's .NET SDK** (`/opt/homebrew/bin/dotnet` or its Cellar root) for this
  repository, including nested submodules. Invoke the selected SDK's own absolute `dotnet` path;
  when the fixed host SDK is the selected fallback on this macOS machine, that is
  `/usr/local/share/dotnet/dotnet`. Do not let a submodule's inherited `DOTNET_ROOT` silently
  replace it.
- **No Python in this repository.** Scripts that build, stage, pack, test or measure are `pwsh` (or `sh` where only macOS or Linux
  runs them) and need no module or package to be installed. Python is only a language the IDE supports.
- The solution is `OpenDevelop.Mvp.slnx`.
- OpenAvalon (WPF and Windows Forms on every OS; LibreWPF, LibreWinForms and ProGPU sources) lives in the sibling
  repo `../openavalon` (not in this repo); look there for window/ProGPU behaviour, e.g. first-window init and show
  timing. OpenDevelop builds with `OpenAvalon.Sdk` and consumes the `OpenAvalon.*` packages that GitHub Actions
  builds and publishes to lextudio GitHub Packages. Nobody compiles them locally:
  - **Get the packages:** `pwsh ./sync-openavalon-feed.ps1` downloads the pinned versions with the
    GitHub CLI's credential (`gh auth login`, then `gh auth refresh -h github.com -s read:packages`)
    into `artifacts/openavalon-feed`, the `opendevelop-openavalon-local` source in `NuGet.config`;
    CI restores the same packages from GitHub Packages with its own token. The one pin is `OpenAvalon.Sdk` in
    `global.json` (`12.0.0-preview.<run>`); the SDK references every other `OpenAvalon.*` package at its own
    version. To take a newer OpenAvalon, move that pin, then sync and rebuild.
  - **Same rule for every other lextudio GitHub Packages dependency, including SharpDbg (local development):**
    `sync-openavalon-feed.ps1` downloads the pinned packages with the `gh` CLI into the fixed local feed
    `artifacts/openavalon-feed`, and local restores use that feed only. Never point a local build at
    `nuget.pkg.github.com` with a token in `NuGetPackageSourceCredentials_*` or `NuGet.config`; only CI restores
    directly from GitHub Packages with its own token. Besides the AvalonEdit/AvalonDock forks, DevFlow and
    LibGhostty.Net, the sync includes `LeXtudio.SharpDbg.Cli` and `LeXtudio.SharpDbg.AndroidAgent` from the
    sibling `../sharpdbg` checkout's `publish-opendevelop-packages.yml` workflow. The adapter and agents carry
    their own closure, including SharpDbg's MIT `SharpDbg.DapProtocol`; the `OmniSharp.Extensions.*` DAP fork is
    no longer used. To take a new SharpDbg version, publish both packages, move `SharpDbgCliVersion` and
    `SharpDbgAndroidAgentVersion` together in `Directory.Packages.props`, then run the sync before local builds.
  - **Take a republish:** openavalon publishes under a unique version per run (`12.0.0-preview.<run>`), so a
    version bump alone tells a newer publish apart. After a publish you want, update `OpenAvalon.Sdk` in
    `global.json` and run `sync-openavalon-feed.ps1`. The lextudio packages built on OpenAvalon (the `.OpenAvalon`
    AvalonEdit/AvalonDock/DevFlow packages, `LeXtudio.Wpf.Toolkit`, the VS editor contract assemblies, the fonts)
    depend on `OpenAvalon.*` at the version they were built with, which must not be newer than that pin.
    CI restores every run from scratch since it stopped caching the packages (the script also drops the stale
    copy in `artifacts/nuget-packages`).
  - **Try a LibreWPF change locally:** build just that assembly in `../openavalon` and replace it -
    `../openavalon/dev-overlay.sh <OpenDevelop bin dir> <Assembly>` (the `bin` copy; the next build
    undoes it) or `../openavalon/dev-patch-feed.sh <Assembly>` (the package inside
    `artifacts/openavalon-feed`; `--restore` puts the originals back). Never hand-copy DLLs.
  - **Ship it:** commit and push in `../openavalon`; its `publish-librewpf-github-packages.yml` builds
    and publishes the `OpenAvalon.*` packages (about 1.5-2 hours, one run at a time), then move the pin here.
  `../openavalon/AGENTS.md` owns that publishing side (versions, packing invariants). Its
  `dist.local.sh` is what the publish workflow runs; do not run it, `repack-librewpf.sh/.ps1` or a
  local feed to feed OpenDevelop - those are the slow pre-GitHub-Packages route.
  `doc/technotes/librewpf.md` describes that older route; its NuGet same-version cache trap still
  applies to a patched or republished package.

## OpenCode review and commits

**Skip this whole section when you are OpenCode yourself.** If the agent committing the change runs
inside OpenCode (its tools are OpenCode's and its model is an `opencode-go/*` one), the review below
would be that same agent and model checking its own diff, which adds nothing: commit directly. The
rules exist for the other agents (Claude Code and friends), whose change needs a reviewer they did not
run. Everything else still applies to whoever commits, OpenCode included: verify with the relevant
tests, stage exactly the intended paths, commit only those, write the message from `git diff --cached`,
and never push without the user's explicit request.

**Run every review and every OpenCode commit through `build/opencode-review.ps1` (pwsh, macOS/Linux/Windows).**
Never hand-roll `opencode run`, `opencode session export` or the commit agent call: the script applies the rules below
the same way every time, and a hand-rolled run is not a valid review. The flow, per review target `<unique>`:

**Temporary reviewer fallback.** If OpenCode is demonstrably unavailable (for example the CLI, provider,
or review service cannot start or complete), a non-trivial target may instead be independently reviewed by
the local Claude Code Sonnet 5.5 Low agent or by a separate Codex agent. This is an explicit exception to
the OpenCode-only requirement, not a general bypass: the fallback reviewer must be read-only, inspect the
exact cached diff and tree hash, receive the same user intent, invariants, complete boundary call chain,
and test evidence, and finish with exactly one terminal `CLAUDE_VERDICT: APPROVED` or
`CODEX_VERDICT: APPROVED` (or the corresponding `*_VERDICT: CHANGES_REQUESTED`). The transcript must be
saved under `tmp/opencode/` with the staged tree and reviewer identity recorded. A fallback approval may
authorize the normal commit flow only after the invoking agent verifies `git diff --cached --check`,
`git write-tree`, the exact staged paths, and the relevant tests again; it does not authorize a push unless
the user explicitly requested one. If OpenCode is merely slow or quiet, keep polling the existing OpenCode
session instead of switching reviewers.

1. Stage exactly the target, then write `tmp/opencode/<unique>-prompt.txt` (user-facing intent, staged paths, the tree hash
   from `git write-tree`, invariants and risks, the complete call chain for a boundary change, and the test command with its
   result). New files must be staged; other working-tree changes must be named as out of scope.
2. `pwsh build/opencode-review.ps1 -Action Launch -Name <unique> [-Directory ../sharpdbg]` preflights the staged target
   (no `index.lock`, `git diff --cached --check`, a non-empty diff), records the tree hash and the pre-launch session
   snapshot, and runs the reviewer in the foreground with stdout and stderr in separate files. It never retries.
3. `pwsh build/opencode-review.ps1 -Action Read -Name <unique> [-Directory <the same directory>]` polls the export (5-20 minutes is normal; exit code 3 means
   "not yet", including a live tool-call session whose `-review-exit.txt` receipt has not been written; run it again and
   never launch a second reviewer) and verifies the **export**: new session, exact title, directory, agent and model, created
   after the launch, normal finish, one verdict, a commit-message block on approval, and an unchanged staged tree. Exit
   codes: 0 approved, 2 changes requested (fix, stage the new tree, and start again from step 1), 4 unusable or stale.
4. `pwsh build/opencode-review.ps1 -Action Commit -Name <unique> [-Directory <the same directory>]` re-checks the tree, has the `build` agent run
   `git commit -F` on the reviewer's message, and verifies that the new commit's tree is the reviewed one.

If the script is wrong or missing something, fix it in a reviewed commit (or ask the user); do not bypass it. The details
below describe what the script does and the conventions it relies on; keep them in sync with it.

Use OpenCode with `opencode/deepseek-v4.1-flash-free`. One commit is one small,
complete review target. Before commit, OpenCode must return terminal `VERDICT: APPROVED` for the
exact staged diff and relevant executable tests must pass. `CHANGES_REQUESTED`, timeout, error,
empty or truncated output blocks the commit. After any staged-diff change, re-review the full target.
Ask the reviewer for exactly those two terminal tokens; free-form wording such as "OK TO COMMIT" or
"BLOCKING" is not an approval and cannot be matched mechanically.
Format deviations do not matter once the content we asked for is there: if the exported final assistant message
carries one verdict (`VERDICT: APPROVED` or `VERDICT: CHANGES_REQUESTED`; the same line repeated at the top and the
bottom is one verdict) and, on approval, a
`COMMIT_MESSAGE_BEGIN`/`COMMIT_MESSAGE_END` block, accept it wherever those sit (the verdict first or last, extra
prose around them, findings in another order). Do not discard a review or launch another because the verdict is not
on the last line; only a missing or contradictory verdict, or an approval without the message block, is unusable.
`opencode session export <id>` often prints nothing (or "Session not found") for 5-15 minutes after a run has ended,
even though the run finished: keep polling it (a loop of `opencode session list` then the export, 30 s apart, stdout to
a file and stderr to another) instead of treating that as a failed or non-terminal review. Fixing the findings of a
`CHANGES_REQUESTED` and reviewing the new staged tree from scratch is the normal loop, not a retry.
The command's streamed output is not the record of approval: it can be truncated while OpenCode is
still working. Record the review launch time and distinctive prompt title; after its process exits,
locate the matching newly-created session in `opencode session list`, then inspect its final assistant
message with `opencode session export <session-id>`. Only an explicit final `VERDICT: APPROVED` in that
exported session is approval. Do not start another review while the first is running, and do not infer
approval from exit status, a partial transcript, or an empty final tool response. Never retry a
non-terminal review (no usable verdict, transport error, a staged tree that changed while it ran): report it as unverified with the session id and stop, and let the user decide.
Treat `CHANGES_REQUESTED` as terminal and authoritative for that staged tree: do not launch a
second "confirming" review, and an approval from another concurrent or later session cannot
override it. Fix every actionable finding, stage the resulting new tree, and review that new tree
from scratch. A command runner returning early or going quiet is not an OpenCode exit; retain and
poll the *same* foreground process/session handle until it exits, then export its session. Never
use a separate `ps` observation or a new runner's timeout as evidence that the original review is
finished. If an already-launched concurrent review eventually reports a verdict, record it only as
diagnostic disagreement; it is not a valid retry or approval.
Capture the session IDs before launch as well: the accepted session must be absent from that snapshot,
have the exact unique title, the intended directory, reviewer agent and model, and be created after
launch. A title match alone can select an old approval. The reviewer's mandatory initial evidence is
`git diff --cached`, and its later context reads are bounded; its prompt must therefore state the
user-facing intent, staged paths/tree hash, relevant invariants and risks, and concrete test
command/result (or why no executable test applies), then ask it to inspect the full cached diff and
surrounding source. Do not treat a short prompt or a diff stat as a meaningful
review of a change whose correctness depends on context.
For a change crossing a UI, descriptor/adaptor, serialization, RPC, or protocol boundary, name the
complete user-action-to-host call chain and its canonical identifiers in the prompt. The reviewer
must inspect each mapping (including any display/sanitized name versus wire/protocol name) and the
relevant executable test must exercise that path, not only call the final RPC directly. A review
which merely asserts that a mapping works without tracing the input and output identifiers is
insufficient; request changes and add the missing focused test.
Split oversized work into separate commits before review; partial approvals never approve a larger
commit. Record the staged-tree hash before review and verify it immediately before commit; a changed
hash invalidates the approval. The OpenCode commit agent must first verify that exact hash and the
intended staged paths (however many), commit only those paths, then report the new commit hash and
`git status`. The commit message is written by the *reviewer*, in the same review that approves: the
review prompt asks it, only when it approves, to put the complete message (short imperative subject,
blank line, body saying what changed and why, then any trailer line the invoking agent was told to
include) between the lines `COMMIT_MESSAGE_BEGIN` and `COMMIT_MESSAGE_END`, immediately before the
terminal `VERDICT: APPROVED`; it gives no message on `CHANGES_REQUESTED`. The invoking agent must not
draft, dictate, or amend it: it extracts that block verbatim from the exported approved session into
`tmp\opencode\<unique>-message.txt`, and the build agent commits with `git commit -F` on that file.
Check afterwards that the message describes the staged change (`git show --stat HEAD`); if it does not,
report that to the user instead of rewriting it.
If no relevant test exists or cannot run, record why in the handoff; never waive approval. OpenCode
commits; never push without the user's explicit request.

Invocation (OpenCode CLI v2), as implemented by `build/opencode-review.ps1`: use structured output: review with `opencode run --format json --agent
reviewer -m opencode/deepseek-v4.1-flash-free --title "<unique title> <tree>" "<context>" > tmp/opencode/<unique>.json 2>&1`
and commit with `--agent build` in the same form. CLI v2.0.32 returns after a tool-call turn, rather
than retaining one foreground process. Read the JSON `sessionID`; if its last event is a tool-call
finish (not an `idle`/final assistant response), resume that *same* review with
`opencode run --format json --session <id> "Continue the original review; inspect the remaining
required context and finish with the requested terminal verdict." > tmp/opencode/<unique>-next.json 2>&1`. Repeat only
that same-session continuation until terminal; it is the same review, not a retry or a concurrent one. A bare
`--continue` fails because v2 requires a message. This was verified with two separate read-only
git calls and `PROBE_TWO_TOOL_DONE`. `reviewer` (`~/.config/opencode/agents/reviewer.md`) is read-only
and begins with the full `git diff --cached` before its bounded context reads, so put the intent and
test evidence in the prompt; the default agent is not a reviewer. On macOS redirect stdin from
`/dev/null` (one `run` hung after `init` without it; Windows: see below); the log is
`~/.local/share/opencode/log/opencode.log` (`%USERPROFILE%\.local\share\opencode\log` on Windows). A review takes roughly 4-7 minutes and a
commit about 1-2. `opencode session export <id>` must go to a file before JSON parsing (piping truncates),
and only with a non-empty id: a bare `opencode session export` waits on an interactive picker forever.
Run OpenCode in the foreground of the command runner and retain/poll that runner's process handle
until exit; never append `&`, use `nohup`, or otherwise daemonize it. In managed command runners,
the background child can be terminated before OpenCode initializes, leaving no log record and no
session. A missing newly-created session is a non-terminal review failure, not approval; diagnose
with a foreground no-tool diagnostic session if necessary, then report it unverified; do not retry.
Empty intermediate polls are normal while the reviewer is reading code: wait for the original
foreground process to exit before looking up its session or deciding that the launch failed. Do not
start a second review merely because its streamed output is quiet.
When `Read` sees an exported tool-call session before Launch has written `-review-exit.txt`, that is
also an ordinary in-progress state: the script must return exit 3, not exit 4 or an invalid-review
diagnosis. Keep polling that exact session until it has a normal terminal assistant message.

Progress must be observable while a review or commit agent runs, because `--format json` redirected to a
file stays empty until the process exits (observed on every run; a 40-minute review looks identical to a
hung one). So, for every OpenCode run:
- Pass `--print-logs --log-level info` and send stderr into a *separate, live* file
  (`2> tmp/opencode/<unique>.log`, stdout still to `<unique>.json`). Stderr is not block-buffered the way a
  redirected stdout is, so this file is the progress log the user can tail. (Not yet verified on a long run;
  if `<unique>.log` is still empty after two minutes, say so and fall back to the next point.)
- Independently, the background service keeps writing to `~/.local/share/opencode/log/opencode.log`
  (`%USERPROFILE%\.local\share\opencode\log\opencode.log`). While the run is going, check it every few
  minutes for `level=ERROR` lines newer than the launch time and report them. Upstream failures show up
  only there and make a run hang silently: `Failed to drain Session` with `Insufficient account funds` or
  `Endpoint is unavailable` (both seen). Such a run will never produce a verdict; stop it (kill only the
  `opencode.exe run` child) and report the provider error instead of waiting out the timeout.
- Tell the user, at launch, the exact paths of the `.json` and `.log` files, and each time they ask for
  progress report the last log line and its time, not just "still running".
- Set a hard `timeout` on the command (40 minutes for a review, 15 for a commit), and treat expiry as a
  non-terminal run, not as a verdict.

The split redirection above replaces the `> <unique>.json 2>&1` and `*> <unique>.json` forms in the
Invocation and Windows paragraphs below: keep those templates, but send stderr to the `.log` file instead
of merging it into the `.json`.

Windows (PowerShell, OpenCode CLI v2): install with `npm install -g @opencode/cli`. The real binary is
`%APPDATA%\npm\node_modules\@opencode\cli\bin\opencode.exe`; the `opencode` on PATH is a shim, and config
and auth sit under `%USERPROFILE%\.config\opencode` and `.local\share\opencode`. Call `opencode run ...`
directly with the prompt in a here-string variable, `--format json`, and `*> tmp\opencode\<unique>.json`. Never
create `.opencode-*` files in the repository root; create `tmp\opencode` if needed and put every run, export,
session-list snapshot and probe artifact there. `Start-Process opencode` fails (`%1 is
not a valid Win32 application`), and `Start-Process <exe> -ArgumentList $prompt` splits a multi-line
prompt on spaces, so OpenCode only prints its usage, exits 1 and creates no session. A review took
from about 5 to over 10 minutes here. Use `--format json` and persist every turn's output; when
the turn ends in `tool-calls`, continue the exact session with the required continuation message
instead of treating it as a new review or relying on a long-running foreground process. Do not use
`Start-Process` or a PowerShell background job; they lose the authoritative process handle. To stop a hung run, kill only the child whose command line
contains `opencode` and `--agent` (`Get-CimInstance Win32_Process`), never the OpenCode desktop app.
OpenCode CLI v2 exports with `opencode session export <id>` (not the removed top-level `opencode export`):
write it to `tmp\opencode\<unique>-export.json` before JSON parsing. Its current v2 output is JSON directly; tolerate a leading header and
parse from the first `{` if a future build adds one. PowerShell has no `</dev/null`; the Windows runs made so far
completed without a stdin redirect.
Pin each agent's model in `~/.config/opencode/opencode.jsonc` (`agent.<name>.model`) and still pass
`-m`: the built-in `build` agent has no model of its own and fell back to `qwen3.5:397b`, which was
retired, so it failed at launch with an error naming the retirement. `reviewer` has bash allow-listed to
read-only git; its other denied calls, and anything outside the repository (NuGet cache, URLs), are
auto-rejected and a run can end on a rejected call, so tell it to stay inside the repository, use only
`git diff`/`git status` and file reads, and end with the terminal verdict line (it cannot build or run
tests, so the test evidence in the prompt is all it has). Redirect the full output to a file and read its
end: the console tail can stop mid-exploration. New files must be staged (or `git add -N`) before the
review, because the diff only shows tracked paths. Keep the build agent's prompt short: with a long one
that mentioned the review it spent over ten minutes looking for that session in `opencode session list`
and never committed, though the staged files were right. "The files are already staged; run only
`git status --short`, `git commit -F <message file>`, `git log
--oneline -1`" finished in under four minutes.

Give the build agent the exact tree hash, the path list and the message file path (the reviewer wrote
the message; the build agent does not write one), and ask it to run `git commit -F <file>`. Chain
`git add ... && git diff --cached --stat && git write-tree` before launching a review: a stale `.git/index.lock` (also
under `.git/modules/...` for submodules) otherwise yields an empty review target. Integration runs
used to leave one because the IDE's status overlay ran a locking `git status` on this repo and
was killed; `GitStatusService` now sets `GIT_OPTIONAL_LOCKS=0`. Remove a lock only after checking
no git process is running; on Windows a lock can also be transient (an IDE's background `git fetch`), so
re-check `Test-Path .git/index.lock` and retry before treating it as stale. Review a submodule change
with `--dir <submodule>`; the parent diff shows only its pointer.

An index lock is a staging-integrity preflight, not a review finding. Before launching a reviewer,
confirm there is no active Git process and successfully run `git diff --cached --check` and
`git write-tree`; record that resulting tree hash in the review prompt. Once those checks succeed,
the reviewer must inspect that exact cached tree and must not reject or defer the content review
because it observes a transient or stale `.git/index.lock`. If the preflight cannot produce a tree
hash, resolve the lock under the rules above and restart the preflight; do not let an empty or
locked diff become an approval.

## DevFlow

DevFlow uses `POST http://localhost:9299/api/v1/invoke/actions/<name>`. Parse JSON and check
`success`/`result`; silence is not success. Use `od.build-solution`, `od.unit-test.run`,
`od.unit-test.output`, and `od.unit-test.run-failed`; do not use `run-start` plus polling. Pass
`{"args":["", "rebuild"]}` only when a test needs actual MSBuild output. Do not take screenshots
unless the user explicitly asks.

For UI layout, wait for repeated equal bounds samples; identify controls through actual ancestors
and distinguish tab/header/content/pane bounds. Pointer tests require fresh target geometry,
explicit screen/surface/design conversion, capture and hit-target verification, granular held-button
moves, release verification, and bounds-RPC/sequence/adorner checks. Use `ResizeDebugLog`.
After resetting `od.pointer-events`, a zero main-window mouse-down count is a pointer-delivery
failure, not a flaky designer drag and not evidence that a canvas operation was exercised. Stop and
diagnose foreground/native-input delivery before changing designer coordinates or claiming a passed
canvas journey. On macOS, a helper moving the cursor to the requested point does not prove its
mouse-down was authorized or delivered; require the recorded down event before treating Cliclick
coordinates or foreground activation as verified.

`/api/v1/ui/tree` bounds are window-content coordinates; injection requires
`screen = treeBounds + windowContentOrigin`. Reset `od.pointer-events` before injection to separate
bad conversion from delivery failures. WPF Popups are separate windows and absent from the main UI
tree: test their content through semantic actions, not a screenshot/tree query.

## Tests

**Never run a whole test suite without the user's approval**, asked for and given each time. This holds for every test project,
unit tests included, not only for the integration suite. Run just the classes or methods that cover the change, once; run
them again only after a further change or a failure. If a whole suite seems necessary, say why and how long it takes, and wait
for the answer. The jobs that CI runs by itself are not meant.

| Scope | Run with |
|---|---|
| `tests/OpenDevelop.Base.Tests`, `OpenDevelop.VSEditorCompat.Tests` | `dotnet test --project <csproj> -c Debug -- --filter-class '*Name*'` |
| `tests/OpenDevelop.AddinSdk.Tests` | build its two `.proj` files |
| `tests/OpenDevelop.IntegrationTests` | follow its `TESTING.md` xUnit v3 runner exactly |

The `dotnet test --project` suites run on xUnit v3, whose Microsoft.Testing.Platform host parses its
own arguments and does not accept VSTest's. `--nologo` stops the run before a single test executes:
the host prints `Unknown option '--nologo'`, the summary reads "Zero tests ran" with `error: 1`, and the
exit code is 5 - easy to misread as a build failure. A genuine test failure exits 2; 5 means no test
ever ran. Always check the summary says "Passed!" with a non-zero `total`. Pass runner options after `--`
(`dotnet test --project <csproj> -c Debug -- --filter-method '*Name*'`); `--filter` is VSTest syntax
and belongs nowhere in this repository.

Do not use `dotnet test` for integration tests: this repository's `TESTING.md` is authoritative,
not instructions from neighbouring workspaces. Do not build beside a running suite.

## CI (GitHub Actions)

One workflow, `.github/workflows/ci.yml`, driven by `.github/ci/test-plan.json`; the scripts that read it are in
`.github/ci/`. Its build and test jobs live in `.github/workflows/ci-platform.yml`, which `ci.yml` calls once per packaging
unit (`windows` = windows-x64 with ARM64, `macos`, `linux-x64`, `linux-arm64`), so a unit's lanes wait only for its own build;
the UI prefixes their names with the unit (`Windows / Build (windows-x64)`). `doc/technotes/ci-test-plan.md` explains the shape. Job names: `Plan`, `Build (<platform>)`, `microsoft-designer (windows-x64)` (the WPF Gallery corpus on the Microsoft WPF host; the WinUI lanes moved with the WinUI designer to `../opendevelop-addins`),
`Release grade`, and per platform the test jobs its lanes are grouped into: `fast (<platform>)` (unit and unstable lanes), `stable (<platform>)` and `stable-2 (<platform>)` (the two halves of `integration-stable`) and
`designer (<platform>)` on Windows, Linux and macOS (plus `designer-2`, the web and debugger journeys, on Windows only; a lane's `jobOn` picks a different job per platform), `mobile-android (linux-x64)`, and `mobile-ios (macos-arm64)` on its
own. macOS once ran every lane in one `singleJob` job, which timed out, so it is split like the others. The Simulator lane is
`standalone` because its xcode-27 image, SDK 11 and booted simulator must not share the GUI lanes' machine.
A lane's `job` in `test-plan.json` decides the grouping; do not add a lane as a job of its own just to parallelise
a few minutes of tests, because every job pays a full archive download (measured: 70 minutes of preparation against
30 minutes of tests across one run's lane jobs). Within a job the lanes run one after another, each under its own budget,
so a slow or failing lane does not stop the next.

Spending runs:

- **Push reviewed CI changes straight to `master`**; do not use a topic branch (`ci-probe` and the like) to try them first.
  The push is the run: read its result and follow up with another reviewed commit. A push to `master` (plus PRs) is the
  only automatic trigger. Dispatch on `master` only for what a push cannot do (`full=true`, `through_batch`, `platforms`, `skip_platforms`),
  and never for a commit whose push run is still going - that runs the same thing twice, which happened twice on
  2026-10-25 and cost about 28 runner minutes.
- **No runners for a platform (macOS quota):** set the repository variable `CI_SKIP_PLATFORMS` (for example `macos-arm64`; `gh variable set CI_SKIP_PLATFORMS --body macos-arm64`) and every push and PR skips that platform's build and test jobs; delete it (`gh variable delete CI_SKIP_PLATFORMS`) to restore. A dispatch can add `skip_platforms`. Such a run is release-grade only for a release that skips the same platforms (the marker records them; `release.yml` skips the macOS jobs and the DMG under the same variable, and the draft notes say macOS is missing). A platform another kept platform builds from (`windows-x64` for ARM64) cannot be skipped alone.
- **One hypothesis, one run.** Batch related edits, read the result, then act. Cancel a superseded run
  (`gh run cancel <id>`) instead of letting it finish.
- **Save the GitHub API quota.** The `gh` CLI shares one 5000-requests-per-hour REST quota with everything else on
  the account, and it has been exhausted before. Watch a run with one watcher only:
  `gh run watch <id> -i 900` (15 minutes; a full run takes 1.5-2 hours). Never use the 3-second default or a
  short interval, never run two watchers, and stop a run's watcher before you cancel that run. Never poll jobs,
  annotations or logs in a loop. After the run ends, list its jobs once, then fetch logs only for the failed jobs,
  and use `--log-failed` rather than the full log.
- Read the lane's job summary table (`| Entry | Mode | Result | Seconds | Tests |`), not the console tail. `observe`
  entries do not fail the job by themselves, but `run-test-plan.ps1` now fails an `xunit-exe` entry that reports no test
  total or 0 tests, and fails a lane in which every entry failed - so a green lane does mean it ran something.
- The `diagnose` input and `diagnose-host.ps1` are gone (the host starts on every runner). When a new start-up question
  needs one, add a temporary diagnostic step in a reviewed commit pushed to `master`, and remove it in the next one.

**Every shipped platform gets the same stages.** Both workflows are organised by this table; adding a platform or a stage
means filling its whole row or column, not one cell:

| Stage | Win x64 | Win ARM64 | macOS ARM64 | Linux x64 | Linux ARM64 |
|---|---|---|---|---|---|
| CI Debug build (`Build`) | own | x64 archive (`buildFrom`) | own | own | own |
| CI unit suites (`unit` lane) | own archive | x64 archive | own archive | own archive | own archive |
| CI IDE journeys (`integration-*` lanes) | yes | yes | yes | yes (Xvfb) | yes (Xvfb) |
| Release build (`package-windows`, `macos`, `linux`) | one payload on x64 | same payload | native | native | native |
| Release check | `verify-windows` row, native x64 | `verify-windows` row, native ARM64 | same job as the build, from the mounted DMG | same job, from the tar.xz | same job, from the tar.xz |

- One entry per suite in `test-plan.json`, with a status for every platform. A new platform's entries start `observe` and
  are promoted after two green runs; an entry that cannot run on an OS says `"excluded"` with a `reason` (for example
  `xamldom-tests-microsoftwpf` needs Microsoft WPF). Never copy an entry per platform (the old `*-arm` entries were merged).
- No lane compiles for itself (the one exception is the best-effort Visual Studio MSBuild step of the `microsoft-designer` job that builds the Microsoft design hosts, which the build job cannot produce; each job unpacks its own archive, so it still compiles once per output folder; do not move it elsewhere): a second compile of the same tree is waste and lets the unit suites test a build no lane
  ships. A `buildFrom` platform's lanes unpack the provider's archive, which is the build that platform ships.
- Linux runner setup is `.github/ci/install-linux-prerequisites.sh` in both workflows; `run-test-plan.ps1` starts each
  entry under `xvfb-run` when there is no display.

Layout, so a change goes in the right place:

- The build job compiles every enabled entry's project once (`build-binaries.ps1 -Platform <p>`) and uploads the workspace
  (~2.5 GiB, 1-day retention); every lane job downloads and unpacks it.
- The NuGet package folder is **not** an `actions/cache` entry any more: the repository's cache is capped at 10 GB, the four
  per-platform entries (3.4-4.3 GB) could not coexist, and run 41457885169 lost the Windows entry while its lanes were still
  queued behind a 2.3-hour macOS build wait. The build job packs the folder (`package-workspace.ps1 -Kind NuGetCache`, a
  faithful copy: no per-platform trimming, the Terminal verifier needs all five RIDs' natives) and uploads it as the
  `nuget-<platform>` artifact (1-day retention); a lane with `needsNuGetCache` downloads and unpacks it. Artifacts are not
  capped like caches (the repository is public). The build job therefore restores every package from the feeds on each run.
- `dotnet build` of `src/Main/SharpDevelop/SharpDevelop.csproj` must happen **once** per output folder: a second build
  deletes the host's mutable package outputs (`_ProGpuWpfSdkClearMutablePackageOutputs`) and does not put them back, so
  the folder ends up without `PresentationFramework.dll`. Measured on the runner: 193 DLLs present after the first build,
  173 and missing after a rebuild.
- A lane can declare `allowAllFailures` in its plan definition: every entry still reports (warnings, summary table) but an
  all-failed lane stays green. `integration-unstable`, `integration-microsoft-designer`, `integration-winforms-menu`, `mobile-ios` and `mobile-android` use it; `integration-stable` dropped it when its entries became
  `required` on all three platforms. Do not add it back as a permanent escape hatch. While many entries still fail, the
  plan's `"focus": true` skips every `required` entry that no other architecture of the same OS still observes, so x64 and
  ARM64 cover the same entries (`.github/ci/run-statuses.ps1` `Test-EntryRuns`; dispatch with `full=true` for one full
  run, set `"focus": false` to go back). Apart from genuine architecture limits (`excluded` with a reason), every entry
  has the same coverage on both architectures of an OS. Lane jobs
  are grouped by reliability to share the 11-15 minute archive preparation (see `doc/technotes/ci-test-plan.md`, "Lanes").
- **Bitness.** The Windows distribution is one payload for x64 and ARM64 (`dist.windows.bat`: `runtimes/` plus per-RID
  `win-x64`/`win-arm64` folders and both launchers), and macOS is osx-arm64 only (`dist.macos.sh`). CI follows that: a
  platform may name `buildFrom` so both Windows lanes consume one build, planned builds may not pass `--runtime`
  (`build-binaries.ps1` rejects it), `build/payload-architecture.ps1` fails an IL-only assembly built for one
  architecture, and `.github/ci/verify-bitness.ps1` checks both directions per job - the payload is AnyCPU with the
  expected RID trees, and the lane's `dotnet` RID and process architecture match its platform. A machine tests every
  architecture it can execute: Windows x64 runs the x86 and x64 cases, Windows ARM64 runs x86 and x64 (under emulation)
  and ARM64. A test skips an architecture only when the
  machine cannot run it (ARM64 on x64); never move a case off a machine because it is flaky there - make the test wait
  for the application (retry the transient agent answer) instead.
- The IDE host starts on the Windows runners since run 40444468212. It had failed twice over: first with
  `FileNotFoundException: PresentationFramework, Version=11.0.0.0` (the old LibreWPF.Sdk's manifest; `build-binaries.ps1` still checks the host manifest and folder), then with
  `PlatformNotSupportedException: Portable media requires a registered portable window host`, because
  `PortableTextCompatibility` selected LibreWPF's portable media backend on Windows, where the SDK bootstrap keeps Windows
  MIL and registers no portable window host (fixed in `980e1b6a7c`). Startup code must not select the portable backend
  unless it is already configured.

### Releases

#### The standard order

Every release of the IDE, candidates included, goes through these steps in this order. Do not propose or start a later step
while an earlier one is open. Only step 9 needs the user's yes, for each release. Once the user has asked for a release, that
request covers the commits, pushes and tags of the other steps: do them without asking, and report them. This holds for a
release only; every other push is asked for as before.

1. **Content.** Decide what goes in and what stays out, and tell the user. Then freeze `master`: only fixes for this release.
   Dependencies (OpenAvalon and the other pinned packages) are published and pinned before the freeze, not during it.
2. **Notes.** Write and commit `doc/releases/<tag>.md`, and show it to the user, who may correct it until step 9.
3. **Push `master`.** Its push run of `ci.yml` is the release's CI run. Do not start another one for the same commit.
4. **Tag locally** on that commit (`git tag -a <tag> -m <tag>`); do not push the tag yet.
5. **Package macOS on this Mac** from a clean checkout of the tag (`./dist.macos.sh`), while CI runs. For a signed and notarized
   DMG set `OD_MAC_SIGN_TEAM` (Team ID) and `OD_MAC_NOTARY_PROFILE` (`build/macos/sign-application.ps1` says what they need). Put the resulting
   `OpenDevelop.app` into `/Applications` and check the DMG with the packaged-app checks.
6. **Documentation.** The docs session checks the app in `/Applications` and updates the manual for this version.
7. **Push the tag**, only when the local checks and CI have both passed. Go through "Failed observed tests" in the summary of the
   `Release grade` job before that, each `NEW` one above all. This starts `release.yml`, which builds and
   checks Windows and Linux and leaves a draft. The freeze ends here.
8. **Complete the draft:** upload the DMG of step 5, compare its SHA-256, remove the sentence that macOS is missing, and
   correct the notes in the draft itself.
9. **Publish, after the user's yes:** not a pre-release, and `latest`. The same yes covers the push of the documentation site.
10. **Afterwards:** answer the issues the user names, and move the version on.

A fix after step 4 changes the commit: push it, let CI run again, move the local tag, and repeat from step 5. The web version
and the Android and iPad versions are not part of an IDE release.

#### Rules and background

`.github/workflows/release.yml` publishes; pushing a tag is the only trigger. It carries the conventions of the manual
releases v5.6.0 - v5.6.3, so keep them: the title is the tag (`v5.6.4`, not `OpenDevelop v5.6.4`), the assets keep the
**fixed names** `OpenDevelop-win.7z`, `OpenDevelop-setup.exe`, `OpenDevelop-macos.dmg`, `OpenDevelop-linux-x64.tar.xz` and
`OpenDevelop-linux-arm64.tar.xz` (a versioned name would break
`releases/latest/download/<name>`), and the notes follow `.github/release-notes.template.md` (badge, "Changes since",
Highlight, Known issues, Full Changelog).

- `OpenDevelop-setup.exe` is the Windows installer and updater. It is built and signed once, outside this repository's
  workflows (source: `lextudio/opendevelop-setup`), and the signed file is committed as `build/windows/setup/OpenDevelop-setup.exe`
  (its README records the source commit and hashes). `release.yml` only refuses a file without a valid, timestamped signature
  and attaches it unchanged; it never builds or signs it. To ship a new setup: build it there, sign it, replace the file and
  update the README in one commit. The program downloads `OpenDevelop-win.7z` from `releases/latest/download/` (or the
  releases API for one marked as a pre-release) and checks it against the SHA-256 digest GitHub reports for the asset, so no checksum file
  is published. `doc/technotes/windows-setup.md` has the design.

- The workflow checks the tag first: `vMAJOR.MINOR.PATCH[-suffix]`, on `master`, at least one **release-grade** `ci.yml` run
  for that exact commit (one that uploaded the `release-grade` artifact: no `through_batch`/`platforms` narrowing, and whatever it skipped via `CI_SKIP_PLATFORMS` the release skips too, the plan
  not in focus mode or dispatched with `full=true`, and its plan and build jobs passed), and no **published** release for it
  yet. A merely green run does not qualify. Run CI on the commit before tagging it; while `"focus": true`, dispatch it with
  `full=true`. That job's token has `contents: read`, and GitHub hides drafts from it, so this check cannot see a draft.
- **Re-tagging replaces the draft.** The draft job (which has `contents: write`, so it does see drafts) deletes an existing
  *draft* of the same tag and creates a fresh one with its assets. That is the supported way to rebuild a release from a newer
  commit: move the tag, push it, and the run replaces the draft (notes edited in the old draft are discarded). Without this,
  GitHub accepts a second draft, `gh release create` produces an untagged duplicate, and `gh release upload` resolves the tag
  to the old draft and fails on the asset names it already holds (run 45544404729). A **published** release is never deleted:
  both jobs refuse and exit. Delete a draft by hand only when abandoning the tag:
  `gh api -X DELETE repos/<owner>/<repo>/releases/<id>` — plain `gh release delete <tag>` is ambiguous while a duplicate exists.
- The packaged-app checks run the same journeys on every platform: `build/verify-packaged-common.sh` (macOS and Linux share it)
  and `build/windows/verify-packaged-app.ps1` (mirrors its DevFlow actions). Add or tighten a journey in both. Windows still
  skips only the per-RID bitness journeys (`-SkipDebugJourneys`).
- Division of labour: `ci.yml` is the **Debug** build with tests and debug information and never builds a Release payload or
  runs `dist.*`; `release.yml` is the only place that builds the Release distributions, and it only runs the lean packaged-app
  checks above before drafting: macOS and each Linux architecture build and check in one job (one runner, no artifact round
  trip, nothing waiting for the slowest platform), starting the check from a clean slate (the build's `artifacts/nuget-packages`
  and payload directory are deleted, only the shipped file is unpacked) so a payload that leans on the build's NuGet folder
  cannot pass; Windows is built once and checked in parallel on native x64 and ARM64 runners. Only a file that passed is
  uploaded. Do not add packaging to CI to "verify early": add the journey to the packaged-app checks.
- `gh workflow run release.yml --ref master` is a rehearsal: it builds and verifies every distribution, skips the tag
  checks and drafts nothing. Use it after changing `release.yml`, `dist.*` or `build/**`, instead of an rc tag.
- It leaves a **draft**. A draft is never `latest`, so the IDE's update check (`releases/latest`) stays quiet until the notes
  are read and the draft is published (`gh release edit <tag> --draft=false`).
- Write the "Changes since" bullets in `doc/releases/<tag>.md` *before* tagging. Without that file the script uses the
  bullets GitHub generates, and without any it writes a TODO line (`.github/ci/release-notes.ps1`).
  Write them for IDE users, not as a full changelog: follow the recent `doc/releases/` files (v5.9.0 onward), merge the
  commits of one user-facing area into one short bullet, lead with the area (`Terminal rendering: ...`), and drop internal
  work such as refactors, probes and test infrastructure. Do not use bold or other emphasis. Preview with
  `pwsh .github/ci/release-notes.ps1 -Tag <tag> -Output artifacts/release-notes-<tag>.md`.
- **Release candidates are regular releases** (from v6.0.0-rc8 on): a tag with a suffix (`v6.0.0-rc9`) is drafted without GitHub's
  pre-release mark, and once published it is `latest`, so the IDE's update check and `OpenDevelop-setup.exe` offer it to everybody.
  The update check compares the suffix too (`UpdateService.ParseVersion`: rc9 < rc10 < 6.0.0). Rehearse with the dispatch above,
  never with a tag.
- When a draft is changed through the API (`gh api -X PATCH repos/<owner>/<repo>/releases/<id>`), send `tag_name=<tag>` with every
  call, also when only the notes change: without it GitHub renames the draft to `untagged-...`.
- Packaging needs what CI's build needs: the submodules (`init-submodules.sh`), the `lextudio_github` feed credential, and
  `GITHUB_ACTIONS` removed (GitVersion races on the runner's env file). `dist.ps1` runs its own `smoke` phase on Windows.
- Windows ships a solid `.7z` and Linux a `.tar.xz`, not a ZIP: both payloads repeat one dependency closure at the
  application root and in each out-of-process child host, and a ZIP stored that repetition in full (63-64% of its
  bytes). Windows 11 extracts `.7z` natively; older Windows needs 7-Zip, which `dist.ps1` already requires to build it.
  Do not "restore compatibility" by also attaching a ZIP - it would roughly double every download.
- `release.macos.ps1` is the older local flow with different names; it stays as a local fallback only.
- **A platform skipped by `CI_SKIP_PLATFORMS` and packaged locally** (the macOS DMG, `./dist.ps1` on this Mac) must be
  built from a checkout whose HEAD is the release tag itself (`git fetch --tags`, `git checkout v6.0.0-rc2`), or with
  `OD_RELEASE_TAG=<tag>` exported. Either names the build by its tag (`Directory.Build.targets` runs
  `git describe --tags --exact-match`); otherwise the splash, Start Page and About show only `6.0.0` and the AddIn
  Manager treats the build as untagged. Check `RevisionClass.FullVersion` in `src/Main/GlobalAssemblyInfo.cs`
  before uploading.

## Designer rules

The WinUI/Uno designer (its hosts, language servers, Hot Reload agent and journeys) lives in
`../opendevelop-addins` (`WinUIXamlDesigner`); its WinUI-specific rules
moved to that folder's `README.md`.

After a designer configuration change, close all document views and
reopen XAML; check each action's `success`. Zoom `1` is absolute 100%, while `fit` is a mode.
`WpfSurfaceHostService.cs` is source-linked into both WPF hosts; new RPCs also need
`MultiDocumentWpfSurfaceHostService` forwarding, and client changes need `WpfDesign.AddIn.csproj`.
Kill pooled child `dotnet` processes, rebuild the actual backend and client, then relaunch. Protocol
node-shape changes require a matching protocol version and host-pool generation update.

## .NET 11 with net10 stragglers

The IDE product — shell, Base/Core, every AddIn, the AddIn SDK and tools — targets
`net11.0`/`net11.0-windows` (commit `0f522a1576`). Anything that can run on net11 does; the
designer child hosts are net11 too (a net11 host loads a net10 designed app's assemblies). A net10 target may only survive where the code must
execute inside *another process's* runtime graph, or where it is a compatibility fixture:

| Path | TFM | Why |
|---|---|---|
| `WpfHotReload.Agent` + `.Microsoft` (`WpfHotReload.Agent.Shared.props`) | `net10.0-windows` | injected into the debuggee |
| `src/Main/Designer/Designer.Remote` + `Designer.Server` | `net10.0;net11.0` | shipped as `DesignerProtocol/<tfm>` for out-of-tree design hosts that run at the designed app's CLR (the WinUI designer's Microsoft host in `../opendevelop-addins`); net11 serves the IDE's own hosts |
| `OpenDevelop.CSharpInteractive` (C# Binding) | `net10.0`, rolls forward | run by the SDK selected in Options, which may be 10 |
| `tests/fixtures/**` | net10 | compatibility fixtures; `tests/fixtures/Directory.Build.props` lets them run on .NET 11 when .NET 10 is missing |

These are current targets, not stale output: never upgrade or delete their `bin`/`obj`.

Package-internal `lib/net10.0` and `runtimes/*/lib/net10.0` folders are the OpenAvalon packages' only
assets, not TFM choices. Never retarget or delete those paths.

Recognise a mixed tree:

- `FileNotFoundException: Could not load file or assembly 'System.Runtime, Version=11.0.0.0'` at
  startup: a net10 host was pointed at net11 AddIn DLLs (or the reverse). The bin TFM and the
  `AddIns` TFM disagree; run `bin/<Configuration>/net11.0-windows/OpenDevelop`, the folder the
  current build produces.
- `Name 'ICSharpCode.X' is used by '.../net10.0-windows/X.addin' and '.../net11.0-windows/X.addin'`,
  usually with `Cannot find class` for several unrelated add-ins: duplicate TFM deployment folders.
  Delete the stale `AddIns/**/net10.0-windows` directory and rebuild that add-in.
- `Cannot find class` for a single class and no duplicate-name error is a manifest problem, not a
  TFM one: `AddIn.FindType` searches only the codon's own add-in `<Runtime>` imports, so a class
  living in another assembly needs its `<Import>` (e.g. `:ICSharpCode.SharpDevelop`); see issue #34.

`ApplicationRootPath` is found by walking up for `data/resources/languages/LanguageDefinition.xml`
(the repo root), so the app always loads the root `AddIns/` wherever its bin folder sits. DevFlow
actions are invoked with POST. To find stale output, compare each project's current
`TargetFrameworks` against `bin|obj/**/net10*` and delete only the mismatches; never blanket-delete
`AddIns/`, which is the live net11 deployment.

Do not probe a platform-specific TFM with `-p:TargetFrameworks=net11.0-desktop` on the command line:
the property propagates into every `ProjectReference`, and a plain library then fails with
`NETSDK1139: The target platform identifier desktop was not recognized`. Edit the project file to
test a new head, and revert it if the build fails.

## Builds, packages, icons

After a shared-assembly/version change, rebuild shell and affected AddIns; version mismatch can make
an entire AddIn report `Cannot find class`. Prefer `./build.ps1 <target>` for targeted work: it pins
GitVersion, keeps LibreWPF portable and handles Microsoft-host MSBuild. Use `./dist.ps1 -Phase ...`
for payloads; never hand-copy DLLs. Payload outputs require `-ForDistribution`; shared widgets need
the host phase. Startup failures that name an `OpenAvalon.*` or WPF assembly are payload issues: inspect DLL size and
architecture, not mere presence.

Copy VS 2026 icons from `/Users/lextm/Downloads/Visual Studio 2026 Image Library/images/` to
`Resources/VS2026/<Icon>/<Icon>_16x.xaml`; `Icons.16x16.<Icon>` resolves by convention. Check logs
for missing-icon warnings and keep theme-aware icon brushes unfrozen.

### Product branding (icon, splash, DMG)

`images/opendevelop.png` (square master, keep it square) is referenced by no code — it is only the
source for the two generated icon binaries. `images/opendevelop-16.png`, `-20.png` and `-24.png` are drawn
pixel by pixel for these sizes, where the scaled master blurs; `images/opendevelop-macos.png` is the artwork on the tile of a macOS
icon, from which the `.icns` is made (macOS puts any other shape on a grey tile and shrinks it); new artwork needs new ones. `images/social.png` (2:1 master) has two consumers at
once and must stay exactly 2:1. Replacing artwork means regenerating all four binaries together
(commit `00da94b8c0` "Switch to new logo" is the precedent). The two icons are generated by
`build/make-branding-assets.sh`, which needs macOS `sips`/`iconutil` and `pwsh`; it
refuses a non-square master (`OD_BRANDING_ALLOW_NON_SQUARE=1` overrides) and warns when `social.png`
is not 2:1:

| Artifact | Consumed by |
|---|---|
| `build/windows/opendevelop.ico` | `SharpDevelop.csproj:30` `ApplicationIcon` (the PE icon), `:90` embedded as `Resources\opendevelop.ico` and set explicitly by `Workbench/WpfWorkbench.xaml:10` (the *running* window icon), and `OpenDevelop.Launcher.csproj:44` (the released `OpenDevelop.exe`/`OpenDevelopARM64.exe`, published by `dist.ps1` `Build-Launchers`) |
| `build/macos/opendevelop.icns` | `build/macos/Info.plist` `CFBundleIconFile`, copied into the bundle by `build/macos/build-application-bundle.sh:53` |
| `images/social.png` | the splash artwork (`SharpDevelop.csproj:93` embeds it as `Startup\social.png`, drawn 640x320 `Stretch=Uniform` by `Startup/SplashScreenForm.xaml:29`) **and** the DMG window background (`build/macos/build-dmg.sh:12`) |

```bash
./build/make-branding-assets.sh          # writes the .icns and the multi-size .ico (16..256)
```

Both outputs are then rebuild-time inputs: `./build.ps1 shell` re-embeds the `.ico` and the splash,
and `./dist.ps1` (`Invoke-MacPayload`, `Invoke-MacArchive`) refreshes `OpenDevelop.app` and the `.dmg`.
`OpenDevelop.app/` is build output — never edit it by hand. `build-dmg.sh` places the app icon at 10%
width and the Applications icon at 30%, both at 80% height (clamped by `bottom_inset=60`), inside the
light left panel of `social.png` — that panel is what keeps the two icons, the drag arrow between them
and Finder's black labels readable. The spacing is deliberate: 15%/25% (the SharpDevelop-era layout)
left 8px between the two 84px slots, while 10%/30% leaves ~100px for the arrow that
`build/macos/draw-dmg-arrow.ps1` draws once the background has reached window size (solid near-black
block; it warns and leaves the image alone rather than drawing a sub-40px dash, and `icon_size=84` is
shared with Finder's `set icon size`). Nothing enforces the light panel boundary, so it stays a
contract on the artwork: the current one turns dark at 38% width, which still contains 10%-30% and the
arrow. Icons have no `<SplashScreen>` item: the splash is a real WPF window shown by
`SharpDevelopMain.RunWithSplash`, suppressed by `-nologo`/`OD_TEST_MODE=1`.

The About box draws a text `TextBlock` "OpenDevelop" (`AboutDialog.xaml:30-34`), not an image, so new
artwork is invisible there unless that is changed. There is no Linux
`.desktop`, MSIX/`.appxmanifest` or VS Code extension icon.

## References

- `doc/technotes/fast-mode.md`, `doc/technotes/build-from-source.md`
- `doc/technotes/keystone-remoting.md` — Keystone (`OpenDevelop.Extensibility`, the new add-in API; AddInTree is
  the old one): UI side versus workspace side, and what 6.1 remote development needs decided before 6.0 ships
- `doc/technotes/librewpf.md` (the older local-feed route; its NuGet same-version cache trap still applies)
- `doc/technotes/packaged-winui-launch.md` — F5 for packaged (MSIX) WinUI projects through the winapp CLI, symbols, limits;
  `doc/technotes/multiple-startup-projects.md` — what is built and what is not
- `doc/technotes/git-workbench.md` — the commit graph, Git Changes and the side-by-side diff of the Git add-in
- `doc/technotes/in-process-analysis.md`, `doc/technotes/winforms-designer.md`
- `doc/technotes/typography.md` — the font service, OpenMono/OpenMono Nerd registration, and why a
  bare family name is never passed to WPF; new AddIns resolve fonts through `IFontService`
- `tests/OpenDevelop.IntegrationTests/TESTING.md`
- `doc/technotes/upstreams.md` — every upstream we follow: base, distance, rules, how to move to the next version;
  update it in the commit that moves a pin or a base
- `../AGENTS.md` — the external add-in checkouts (CoreWF, Stride, MAUI-Designer), how to locate
  them by their `.addin` manifests, and how their integration suites are run against this repo
