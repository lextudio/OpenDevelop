#!/usr/bin/env bash
#
# The journeys every packaged-payload check runs, shared by build/macos/verify-application-bundle.sh and
# build/linux/verify-application-payload.sh (source it; it is not an entry point).  The Windows check
# (build/windows/verify-packaged-app.ps1) drives the same DevFlow actions in the same order, so a journey added or
# tightened here belongs there too.  Only what differs per platform stays in the callers: how the app is launched,
# diagnostics on failure, and cleanup.
#
# The caller defines, before sourcing: repo_root, base_url, lease_id, verify_label (a short name for the lease), and a
# fail() that reports and exits.  It may define agent_exited(), a predicate that is true once the app process has died.

claim_lease() {
  local lease
  # A lease request that cannot reach the agent is the first sign the application is gone; route it through fail() so
  # that becomes a dump of the process/log rather than a bare curl exit code.
  if ! lease=$(curl --fail --silent --show-error --max-time 10 \
      -X POST "$base_url/api/v1/agent/lease" \
      -H 'Content-Type: application/json' \
      --data "$(jq -nc --arg id "$lease_id" --arg label "$verify_label" '{action:"claim", leaseId:$id, holderKind:"release-payload-check", label:$label, force:true}')"); then
    fail 'could not claim a DevFlow lease (the application may have exited)'
  fi
  jq -e '.allowed == true' <<<"$lease" >/dev/null || fail "the DevFlow agent refused the lease: $lease"
}

# Prints the parsed inner JSON returned by a DevFlow action.  Claim immediately before every request because the agent
# deliberately uses a short mutation lease, which prevents a slow earlier check from invalidating the next one.
invoke() {
  local action=$1
  shift
  local args response
  args=$(jq -nc '$ARGS.positional' --args "$@")
  claim_lease
  response=$(curl --fail --silent --show-error --max-time 120 \
    -X POST "$base_url/api/v1/invoke/actions/$action" \
    -H 'Content-Type: application/json' \
    -H "X-DevFlow-Lease: $lease_id" \
    --data "$(jq -nc --argjson args "$args" '{args:$args}')") || fail "$action request failed"
  jq -e '.success == true' <<<"$response" >/dev/null || fail "$action returned an unsuccessful envelope: $response"
  jq -er '.returnValue | fromjson' <<<"$response"
}

# seed_workspace_trust <root>...: records the trees these journeys open as trusted in the isolated config directory.
# The shipped default asks before opening a folder it has not been told about, and there is nobody to answer here; this
# is the persisted-decision path (the same workspace-trust.json the IDE writes), not a switch that disables the feature.
seed_workspace_trust() {
  local at
  at=$(date -u +%Y-%m-%dT%H:%M:%SZ)
  jq -n --arg at "$at" --args \
    '{version: 1, trusted: ($ARGS.positional | map({path: ., trustedAt: $at, source: "release-payload-check"}))}' \
    "$@" > "$config_dir/workspace-trust.json"
}

# The agent answers a few seconds before the workbench exists, and until then every action that needs it fails.
workbench_ready() {
  claim_lease
  curl --silent --max-time 10 -X POST "$base_url/api/v1/invoke/actions/od.active-view" \
    -H 'Content-Type: application/json' -H "X-DevFlow-Lease: $lease_id" --data '{"args":[]}' \
    | jq -e '.success == true' >/dev/null 2>&1
}

# wait_for_agent <attempts>: polls every 2 s until the agent and the workbench answer, then requires two
# more workbench-backed reads, because the agent listens before the docking workbench has finished constructing.
wait_for_agent() {
  local attempts=$1 status
  for _ in $(seq 1 "$attempts"); do
    if status=$(curl --silent --show-error --fail --max-time 2 "$base_url/api/v1/agent/status" 2>/dev/null) \
      && jq -e '.running == true' <<<"$status" >/dev/null \
      && workbench_ready; then
      invoke od.active-view >/dev/null
      sleep 2
      invoke od.active-view >/dev/null
      return 0
    fi
    if declare -F agent_exited >/dev/null && agent_exited; then fail 'the application exited before its DevFlow agent answered'; fi
    sleep 2
  done
  fail 'the DevFlow agent or the workbench did not start'
}

verify_solution_build() {
  echo '==> Checking solution loading and build...'
  local solution="$repo_root/tests/fixtures/SolutionExplorerFixture/SolutionExplorerFixture.slnx"
  invoke od.open-solution "$solution" | jq -e --arg solution "$solution" '.success == true and .currentSolution == $solution' >/dev/null \
    || fail 'solution fixture did not open'
  invoke od.build-solution | jq -e '.success == true and .result == "Success" and .errorCount == 0' >/dev/null \
    || fail 'solution fixture did not build cleanly'
}

verify_roslyn() {
  echo '==> Checking the packaged Roslyn child host and project workspace...'
  local csharp_source="$repo_root/tests/fixtures/SolutionExplorerFixture/SampleApp/Program.cs" roslyn_status=''
  invoke od.open-file "$csharp_source" | jq -e '.opened == true' >/dev/null || fail 'C# fixture source did not open'
  for _ in $(seq 1 30); do
    roslyn_status=$(invoke od.language-workspace.status "$csharp_source")
    jq -e '.supported == true and .tracked == true and .metadataReferenceCount > 0' <<<"$roslyn_status" >/dev/null && break
    sleep 2
  done
  jq -e '.supported == true and .tracked == true and .metadataReferenceCount > 0' <<<"$roslyn_status" >/dev/null \
    || fail "Roslyn child host did not provide a project workspace: $roslyn_status"
  invoke od.roslyn-legacy-workspace.status | jq -e '.remoteHostMode == true and .workspaceCreated == false' >/dev/null \
    || fail 'Roslyn fell back to the deprecated in-process workspace'
  verify_roslynator "$csharp_source"
}

# Roslynator's refactorings live in RoslynHost/Roslynator/, copied out of the analyzer-only Roslynator.Refactorings package
# (LanguageServices.Roslyn.csproj). A payload without that folder is not an error anywhere else - the actions are just absent -
# so ask the real light bulb for one: "Comment out class" is a Roslynator refactoring, offered at the class body's brace
# (the second '{' of the fixture, after the namespace's).
verify_roslynator() {
  local csharp_source=$1 brace_offset bulb=''
  echo '==> Checking that the light bulb offers Roslynator refactorings...'
  brace_offset=$(grep -bo '{' "$csharp_source" | sed -n 2p | cut -d: -f1)
  [[ -n "$brace_offset" ]] || fail "could not find the class body brace in $csharp_source"
  for _ in $(seq 1 30); do
    bulb=$(invoke od.editor.bulb-actions "$csharp_source" "$brace_offset")
    jq -e '[.actions[]?.title] | index("Comment out class") != null' <<<"$bulb" >/dev/null && break
    sleep 2
  done
  jq -e '[.actions[]?.title] | index("Comment out class") != null' <<<"$bulb" >/dev/null \
    || fail "the light bulb did not offer the Roslynator refactoring 'Comment out class' (is RoslynHost/Roslynator missing from the payload?): $bulb"
}

verify_terminal() {
  echo '==> Checking terminal shell, output, and both split directions...'
  local terminal terminal_text=''
  terminal=$(invoke od.terminal.new /bin/sh)
  jq -e '.success == true and .pid > 0' <<<"$terminal" >/dev/null || fail 'terminal shell did not start'
  # The marker is assembled by the shell: the echoed command line contains "terminal-%s", only the output contains
  # "terminal-ok", so the check cannot pass on the typed input alone.
  invoke od.terminal.send $'printf \'terminal-%s\\n\' ok\r' | jq -e '.success == true' >/dev/null || fail 'terminal input failed'
  for _ in $(seq 1 25); do
    terminal_text=$(invoke od.terminal.text)
    jq -e '.text | contains("terminal-ok")' <<<"$terminal_text" >/dev/null && break
    sleep 1
  done
  jq -e '.text | contains("terminal-ok")' <<<"$terminal_text" >/dev/null || fail 'terminal did not render shell output'
  invoke od.terminal.split | jq -e '.success == true' >/dev/null || fail 'horizontal terminal split failed'
  invoke od.terminal.split-vertical | jq -e '.success == true' >/dev/null || fail 'vertical terminal split failed'
  invoke od.terminal.list | jq -e '.sessions | length >= 3' >/dev/null || fail 'terminal splits did not create three sessions'
}

# verify_extensibility_host <the folder holding OpenDevelop.dll>.  OpenDevelop.Extensibility extensions run out of
# process by default, in the add-in host that SharpDevelop.csproj publishes to ExtensibilityHost/ next to the IDE
# (SDExtensibilityHost.TryResolveAddInHostPath). Without it extensions silently fall back to running in process.
verify_extensibility_host() {
  echo '==> Checking the OpenDevelop.Extensibility add-in host...'
  local host_dir="$1/ExtensibilityHost"
  for file in OpenDevelop.Extensibility.AddInHost.dll OpenDevelop.Extensibility.AddInHost.runtimeconfig.json \
      OpenDevelop.Extensibility.AddInHost.deps.json OpenDevelop.Extensibility.Remoting.dll OpenDevelop.Extensibility.dll StreamJsonRpc.dll; do
    [[ -f "$host_dir/$file" ]] || fail "the add-in host is missing $file (expected in $host_dir)"
  done
}

# verify_decompiler <path to the packaged OpenDevelop.dll>
verify_decompiler() {
  echo '==> Checking the decompiler...'
  local decompiler_status=''
  invoke od.assembly-project.open "$1" >/dev/null || fail 'the decompiler could not open the packaged assembly'
  for _ in $(seq 1 90); do
    decompiler_status=$(invoke od.assembly-project.status)
    jq -e 'any(.assemblies[]; (.name | startswith("OpenDevelop")) and .completed and .loaded and .done > 0)' <<<"$decompiler_status" >/dev/null && return
    sleep 2
  done
  fail "the packaged assembly was not decompiled: $decompiler_status"
}

verify_wpf_designer() {
  echo '==> Checking the LibreWPF designer child host and its rendered frame...'
  local wpf_solution="$repo_root/tests/fixtures/WpfHotReloadFixture/WpfHotReloadFixture.slnx"
  local wpf_xaml="$repo_root/tests/fixtures/WpfHotReloadFixture/MainWindow.xaml" xaml_outline='' wpf_status=''
  [[ -f "$wpf_xaml" ]] || fail "linked WPF fixture source is missing: $wpf_xaml"
  # The profile-aware XAML language server reads the project's resolved references and answers "restore required"
  # (no outline) for a project that was never restored; nothing in this job builds or restores the fixtures.
  # Run from the repository root: global.json (the OpenAvalon.Sdk pin) is resolved from the working directory.
  (cd "$repo_root" && dotnet restore tests/fixtures/WpfHotReloadFixture/WpfHotReloadFixture.csproj >/dev/null) || fail 'WPF fixture restore failed'
  invoke od.open-solution "$wpf_solution" | jq -e '.success == true' >/dev/null || fail 'WPF fixture solution did not open'
  invoke od.open-file "$wpf_xaml" | jq -e '.opened == true' >/dev/null || fail 'WPF fixture XAML did not open'
  invoke od.xaml.language-server "$wpf_xaml" | jq -e --arg workspace "$(dirname "$wpf_solution")" \
    '.success == true and .key == "LibreWpf" and .server == "WinUiXaml.LanguageServer.dll" and (.arguments | index("librewpf")) != null and .workspace == $workspace' >/dev/null \
    || fail 'XAML file was not routed to the packaged LibreWPF language server'
  for _ in $(seq 1 30); do
    xaml_outline=$(invoke od.xaml-outline.status)
    jq -e '.active == true and .rootChildCount > 0 and any(.outlineNames[]; startswith("Button (PrimaryButton)"))' <<<"$xaml_outline" >/dev/null && break
    sleep 2
  done
  jq -e '.active == true and .rootChildCount > 0 and any(.outlineNames[]; startswith("Button (PrimaryButton)"))' <<<"$xaml_outline" >/dev/null \
    || fail "LibreWPF XAML language server did not return the fixture outline: $xaml_outline"
  invoke od.wpf-designer.activate-design | jq -e '.success == true' >/dev/null || fail 'WPF design view did not activate'
  for _ in $(seq 1 30); do
    wpf_status=$(invoke od.wpf-designer.status)
    jq -e '.backend == "LibreWPF" and .hostAlive == true and .designerLoaded == true and .hasRenderFrame == true and .rootItemType == "Window"' <<<"$wpf_status" >/dev/null && break
    sleep 2
  done
  jq -e '.backend == "LibreWPF" and .hostAlive == true and .designerLoaded == true and .hasRenderFrame == true and .rootItemType == "Window"' <<<"$wpf_status" >/dev/null \
    || fail "WPF designer did not load a rendered frame: $wpf_status"
}

# verify_debugger <path to the packaged AddIns/Debugger> <require: 1 to run the live breakpoint journey, 0 to only check
# the adapter is packaged>.  The caller decides `require`: a platform whose runtime is known to break the debugger
# handshake may skip the live part, but the add-in's files are checked everywhere.
verify_debugger() {
  local debugger_addin=$1 require=$2
  echo '==> Checking debugger launch and breakpoint stop...'
  [[ -f "$debugger_addin/SharpDbg.Cli.dll" ]] || fail 'debugger add-in is missing SharpDbg.Cli.dll'
  [[ -f "$debugger_addin/SharpDbg.DapProtocol.dll" ]] || fail 'debugger add-in is missing SharpDbg.DapProtocol.dll'
  # The adapter's DAP transport is SharpDbg's own MIT DapProtocol. Microsoft's debug protocol package is under a license
  # that cannot be redistributed, and a stale development output folder can still hold a copy of it or of the retired
  # OmniSharp fork (the copy targets never delete).
  [[ -z "$(find "$debugger_addin" -name 'Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.dll' -print -quit)" ]] || fail 'debugger add-in ships Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.dll (not redistributable; the adapter uses SharpDbg.DapProtocol)'
  for retired in 'OmniSharp.Extensions.*.dll' 'System.Reactive.dll'; do
    [[ -z "$(find "$debugger_addin" -name "$retired" -print -quit)" ]] || fail "debugger add-in ships a retired DAP transport file: $retired"
  done
  # What the adapter needs to debug inside a Linux container; everything else for Linux is pruned on the other platforms.
  if [[ "$(uname -s)" == Darwin ]]; then
    for rid in linux-arm64 linux-musl-arm64; do
      [[ -f "$debugger_addin/runtimes/$rid/native/libdbgshim.so" ]] || fail "debugger add-in is missing the $rid debugger shim (debugging in a container)"
    done
    [[ ! -e "$debugger_addin/runtimes/linux-arm64/native/libprogpu_native.so" ]] || fail 'debugger add-in ships Linux files that are not the debugger'"'"'s'
  fi
  for abi in arm64-v8a x86_64 armeabi-v7a; do
    [[ -f "$debugger_addin/android/$abi/libSharpDbg.AndroidAgent.so" ]] || fail "debugger add-in is missing the Android agent for $abi"
    for runtime in dotnet android; do
      [[ -f "$debugger_addin/android/$abi/licenses/$runtime/LICENSE.TXT" && -f "$debugger_addin/android/$abi/licenses/$runtime/THIRD-PARTY-NOTICES.TXT" ]] || fail "Android agent $abi is missing $runtime runtime notices"
    done
  done
  if [[ "$require" != 1 ]]; then
    echo '::warning::Skipping the live debugger assertion (set OD_VERIFY_REQUIRE_DEBUGGER=1 to enforce it).'
    return 0
  fi
  local fixture="$repo_root/tests/fixtures/DebugTestApp" debug_line debug_start debug_output debug_started=0
  debug_line=$(awk '/var message = ComputeGreeting\("World"\);/ { print NR; exit }' "$fixture/Program.cs")
  [[ -n "$debug_line" ]] || fail 'debug fixture breakpoint source line was not found'
  # The check starts the fixture binary, not the project, so a checkout that never built the test tree has nothing to
  # run ("DebugTestApp does not exist and cannot be started").
  if [[ ! -x "$fixture/bin/Debug/net10.0/DebugTestApp" ]]; then
    echo '==> Building the debug fixture the check launches...'
    dotnet build "$fixture/DebugTestApp.csproj" -c Debug -v q -nologo || fail 'the debug fixture did not build'
  fi
  invoke od.open-solution "$fixture/DebugTestApp.slnx" | jq -e '.success == true' >/dev/null || fail 'debug fixture solution did not open'
  invoke od.debug.clear-breakpoints >/dev/null || fail 'could not clear breakpoints'
  invoke od.debug.set-breakpoint "$fixture/Program.cs" "$debug_line" | jq -e --argjson line "$debug_line" '.success == true and (.lines | index($line)) != null' >/dev/null \
    || fail 'debug breakpoint was not set'
  if debug_start=$(invoke od.debug.start "$fixture/DebugTestApp.csproj" true 60); then
    if jq -e --argjson line "$debug_line" '.started == true and .stopped == true and .currentLine == $line' <<<"$debug_start" >/dev/null; then
      debug_started=1
    fi
  fi
  # Recorded before the next calls: a call that hangs (od.debug.stop did on macOS, 120 s timeout) otherwise leaves no
  # trace of whether the session reached the breakpoint at all.
  echo "debug start result: ${debug_start:-none}"
  debug_output=$(invoke od.debug.output || true)
  echo "debug output: ${debug_output:-unavailable}"
  invoke od.debug.stop >/dev/null || true
  [[ "$debug_started" == 1 ]] || fail "debugger did not stop at the fixture breakpoint: ${debug_start:-no result}; output: ${debug_output:-unavailable}"
}
