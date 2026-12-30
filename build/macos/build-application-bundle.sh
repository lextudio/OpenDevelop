#!/usr/bin/env bash

set -euo pipefail

if [[ $# -ne 0 ]]; then
  echo "Usage: $0"
  exit 1
fi

config="${DIST_CONFIG:-Release}"
script_dir="$(cd "$(dirname "$0")" && pwd)"
repo_root="$(cd "$script_dir/../.." && pwd)"
base_dir="$repo_root/src/Main/SharpDevelop/bin/${config}/net11.0-windows"
bundle_root="$repo_root/OpenDevelop.app"
# codesign takes a folder with a dot in its name for a bundle and refuses the application when one lies in Contents/MacOS,
# and there are many (Sdks/OpenDevelop.Addin.Sdk, .vsextension, net11.0). So everything lies in Contents/Resources/app, and
# Contents/MacOS has the program, with links to the rest: .NET follows the one to OpenDevelop.dll, and extensions built with an
# older Addin SDK look for the host in Contents/MacOS.
bundle_macos="$bundle_root/Contents/MacOS"
payload="$bundle_root/Contents/Resources/app"

if ! command -v rsync >/dev/null 2>&1; then
  echo "build-application-bundle.sh: rsync is required to assemble an incremental bundle" >&2
  exit 1
fi

# Do not delete and recreate the complete application bundle on every distribution iteration.
# AddIns alone can contain several gigabytes of dependency closures. rsync --delete retains the
# exact-payload guarantee (stale files still disappear) while reusing unchanged host, SDK, data and
# filtered AddIn files from the previous bundle.
mkdir -p "$payload"
cp "$script_dir/Info.plist" "$bundle_root/Contents"

# Info.plist ships a placeholder version; stamp the real one so Finder, Spotlight and
# "About This Mac > System Report" agree with the version inside the binaries. Both come from the
# same source of truth as the assemblies - the git tag, via GitVersion (see GitVersion.yml) - read
# here out of the generated GlobalAssemblyInfo.cs rather than recomputed, so the bundle can never
# disagree with what was actually compiled.
global_assembly_info="$repo_root/src/Main/GlobalAssemblyInfo.cs"
if [[ -f "$global_assembly_info" ]]; then
  read_const() { sed -n "s/.*public const string $1 = \"\([^\"]*\)\".*/\1/p" "$global_assembly_info" | head -1; }
  major="$(read_const Major)"; minor="$(read_const Minor)"; build="$(read_const Build)"; revision="$(read_const Revision)"
  if [[ -n "$major" && -n "$minor" && -n "$build" ]]; then
    short_version="${major}.${minor}.${build}"
    # CFBundleVersion must increase between releases of the same short version; the commit count
    # since the tag is exactly that counter.
    bundle_version="${short_version}.${revision:-0}"
    /usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString ${short_version}" \
                            -c "Set :CFBundleVersion ${bundle_version}" \
                            "$bundle_root/Contents/Info.plist"
    echo "Stamped bundle version ${bundle_version} (short ${short_version})"
  else
    echo "warning: could not parse a version from ${global_assembly_info}; Info.plist keeps its placeholder" >&2
  fi
else
  echo "warning: ${global_assembly_info} not found (build the host first); Info.plist keeps its placeholder" >&2
fi
if [[ -f "$script_dir/opendevelop.icns" ]]; then
  cp "$script_dir/opendevelop.icns" "$bundle_root/Contents/Resources"
fi

# OpenDevelop locates its addins and data at runtime by walking UP from the
# executable looking for data/resources/languages/LanguageDefinition.xml
# (SharpDevelopMain.FindApplicationRootPath), then loading *.addin from
# <root>/AddIns. The payload must therefore contain data/ and AddIns/ next to
# OpenDevelop.dll — put them beside it so the walk resolves on the
# first step and never escapes the bundle.
populate_repo_payload() {
  local macos="$1"
  local exclude_file="$2"
  rsync -a --delete "$repo_root/data/" "$macos/data/"

  # AddIn build outputs contain their full dependency closures. Files already
  # supplied by the published host resolve from the application base directory.
  # The caller derives this list from *this* host publish, rather than inspecting
  # the existing bundle: the latter also contains prior AddIns on an incremental
  # run and would accidentally exclude the very files that need refreshing.
  # This retains the old basename/locale matching semantics without copying ~2 GB
  # and then walking the bundle again to delete it.

  # Programs that run as their own process: a *.runtimeconfig.json with its *.dll beside it,
  # spawned via `dotnet exec` (design hosts, the SharpDbg adapter, the XAML and Razor language
  # servers). Such a process resolves dependencies ONLY from its own folder - unlike regular
  # AddIn dlls, which fall back to the application base directory - so the basename dedup above
  # would strip exactly the assemblies it needs and the child crashes at startup. Find them by
  # that marker, as dist.ps1 does for Windows: a hand-written list went stale and
  # shipped two language servers without Microsoft.CodeAnalysis (issue 54).
  # - A runtimeconfig without its program, or one of a program the host itself publishes, is a
  #   stray copy from a project reference; honouring it would copy the host's closure.
  # - Hosts on Microsoft.WindowsDesktop.App cannot start on macOS, so they keep the dedup.
  # Entries are rsync include patterns relative to AddIns/; `dir/***` keeps the whole folder.
  # rsync applies rules in order, so these includes must precede the exclude-from below.
  local keep_args=()
  local runtime_config program folder
  while IFS= read -r -d '' runtime_config; do
    program="${runtime_config%.runtimeconfig.json}.dll"
    [[ -f "$program" ]] || continue
    grep -qxF "**/$(basename "$program")" "$exclude_file" && continue
    grep -q 'Microsoft\.WindowsDesktop\.App' "$runtime_config" && continue
    folder="$(dirname "${runtime_config#"$repo_root/AddIns/"}")"
    keep_args+=(--include="/$folder/***")
  done < <(find "$repo_root/AddIns" -type f -name '*.runtimeconfig.json' -print0)
  # An add-in that runs in the extensibility add-in host lists the host-shared files it must carry
  # in <assembly>.alwayscopy (OpenDevelopAlwaysCopy, written by the Addin SDK); that process does not
  # load from the application base directory either (Text Templating needs its System.CodeDom.dll).
  local always_copy_list name relative_dir
  local always_copy_args=()
  while IFS= read -r -d '' always_copy_list; do
    relative_dir="$(dirname "${always_copy_list#"$repo_root/AddIns/"}")"
    while IFS= read -r name || [[ -n "$name" ]]; do
      name="${name//$'\r'/}"
      [[ -n "$name" ]] && always_copy_args+=(--include="/$relative_dir/$name")
    done < "$always_copy_list"
  done < <(find "$repo_root/AddIns" -type f -name '*.alwayscopy' -print0)
  # An MSBuild SDK an add-in ships (<add-in>/Sdks/<Name>/Sdk/Sdk.props, Sdk.targets) is found by its folder, not by
  # name from the application base directory, so the basename dedup must not strip it just because the host's own
  # Sdks/OpenDevelop.Addin.Sdk has files of the same names (v6.0.0-rc6 shipped an empty OpenDevelop.Node.Sdk).
  # A copy of an SDK the host itself carries is still deduplicated.
  local sdk_dir sdk_name
  local sdk_args=()
  while IFS= read -r -d '' sdk_dir; do
    sdk_name="$(basename "$sdk_dir")"
    [[ -d "$src/Sdks/$sdk_name" ]] && continue
    sdk_args+=(--include="/${sdk_dir#"$repo_root/AddIns/"}/***")
  done < <(find "$repo_root/AddIns" -mindepth 2 -type d -path '*/Sdks/*' -prune -print0)

  if [[ ${#keep_args[@]} -eq 0 ]]; then
    echo "build-application-bundle.sh: no out-of-process add-in program found under $repo_root/AddIns" >&2
    exit 1
  fi

  # WorkflowDesigner and StrideGameStudio are independently versioned external addins.
  # Their repositories deploy them into a local installed IDE for their own tests; the
  # base distribution must not carry either stale manifest or implementation.
  # Static archives are link-time inputs. CoreCLR and macOS's dynamic loader cannot load a
  # .a file at runtime, so retaining the ProGPU SDK archives in every AddIn only bloats the
  # bundle (notably the 34 MiB ICU archive replicated across the AddIns tree).
  # The debugger's full-folder inclusion also contains a PE helper. Exclude it before the
  # full-folder includes so --delete-excluded removes stale copies during incremental macOS builds.
  # The debug adapter also runs inside a Linux container, mounted from here, and needs these there; nothing else for Linux
  # ships (see CopyContainerDebuggerFiles in Debugger.AddIn.csproj). Containers on this Mac are ARM64.
  local container_rid container_debugger_args=()
  for container_rid in linux-arm64 linux-musl-arm64; do
    container_debugger_args+=(
      --include="/Debugger/runtimes/$container_rid/" --include="/Debugger/runtimes/$container_rid/native/"
      --include="/Debugger/runtimes/$container_rid/native/libdbgshim.so" --include="/Debugger/runtimes/$container_rid/native/libcapstone.so")
  done
  rsync -a \
    --delete \
    --delete-excluded \
    "${container_debugger_args[@]}" \
    --exclude '*.pdb' \
    --exclude '**/ref/***' \
    --exclude '**/runtimes/win*/***' \
    --exclude '**/runtimes/linux*/***' \
    --exclude '**/runtimes/unix*/***' \
    --exclude '**/*.a' \
    --exclude 'LeXtudio.DevFlow.*' \
    --exclude 'CliclickSharp' \
    --exclude 'Debugger/CliclickSharp.exe' \
    --exclude 'DisplayBindings/WorkflowDesigner/***' \
    --exclude 'DisplayBindings/StrideGameStudio/***' \
    "${keep_args[@]}" \
    ${always_copy_args[@]+"${always_copy_args[@]}"} \
    ${sdk_args[@]+"${sdk_args[@]}"} \
    --exclude-from "$exclude_file" \
    "$repo_root/AddIns/" "$macos/AddIns/"

  # XML files paired with a DLL are compiler/API documentation, not runtime
  # configuration.
  while IFS= read -r -d '' documentation; do
    assembly_name="$(basename "${documentation%.xml}.dll")"
    if [[ -f "${documentation%.xml}.dll" || -f "$macos/$assembly_name" ]]; then
      rm -f "$documentation"
    fi
  done < <(find "$macos/AddIns" -type f -name '*.xml' -print0)

}

src="$base_dir/publish"
if [[ ! -d "$src" ]]; then
  echo "Framework-dependent publish directory not found: $src" >&2
  exit 1
fi
# These payload roots have a different source and their own rsync --delete pass below. Excluding
# them here is load-bearing: otherwise the host sync would delete the previous AddIns tree before
# the filtered AddIns sync can compare it, turning every bundle refresh back into a full copy.
#
# The host publish is RID-less, so it carries every platform's runtimes/ tree. Windows needs its
# win-x64/win-arm64 trees (one payload serves both dotnet hosts there), but macOS can load none of
# them: skip them exactly as the AddIns sync below does. They were ~530 MB of the bundle, including
# a Windows libSkiaSharp.pdb and LibreWPF.Transport's full per-RID managed payload.
# ProGpu.Native.Sdk also brings static archives under runtimes/*/native/sdk. They are inputs for
# native linkers, not CoreCLR/macOS-loader runtime assets, so no installed application needs them.
rsync -a --delete \
  --exclude '/AddIns/***' \
  --exclude '/data/***' \
  --exclude '/Sdks/***' \
  --exclude '/SdkResolvers/***' \
  --exclude '/runtimes/win*/***' \
  --exclude '/runtimes/linux*/***' \
  --exclude '/runtimes/unix*/***' \
  --exclude '**/*.a' \
  "$src/" "$payload/"
# --delete leaves excluded paths alone (and --delete-excluded would also wipe the payload roots
# above), so remove trees an older bundle already carries. That includes the NuGet SDK-resolver
# manifest the app writes into its own SdkResolvers folder when the bundle is launched: it names
# this machine's SDK by absolute path, so a rebuilt bundle must not keep it (issue #21).
rm -rf "$payload"/runtimes/win* "$payload"/runtimes/linux* "$payload"/runtimes/unix* \
       "$payload/SdkResolvers/Microsoft.Build.NuGetSdkResolver"

# Make the Addin SDK part of the installed IDE rather than a separately published
# NuGet package. The resolver is built as part of SharpDevelop's project graph.
sdk_source="$repo_root/src/SDK/OpenDevelop.Addin.Sdk/Sdk"
resolver_source="$repo_root/src/SDK/OpenDevelop.Addin.SdkResolver/bin/${config}/netstandard2.0"
if [[ ! -d "$sdk_source" || ! -f "$resolver_source/OpenDevelop.Addin.SdkResolver.dll" ]]; then
  echo "OpenDevelop Addin SDK/resolver output was not built" >&2
  exit 1
fi
mkdir -p "$payload/Sdks/OpenDevelop.Addin.Sdk/Sdk" "$payload/SdkResolvers/OpenDevelop.Addin.SdkResolver"
rsync -a --delete "$sdk_source/" "$payload/Sdks/OpenDevelop.Addin.Sdk/Sdk/"
rsync -a --delete --include '*.dll' --exclude '*' "$resolver_source/" "$payload/SdkResolvers/OpenDevelop.Addin.SdkResolver/"
cat > "$payload/SdkResolvers/OpenDevelop.Addin.SdkResolver/OpenDevelop.Addin.SdkResolver.xml" <<'EOF'
<SdkResolver><Path>OpenDevelop.Addin.SdkResolver.dll</Path></SdkResolver>
EOF

# OpenAvalon.Runtime carries one native Win32-compatibility shim under the P/Invoke
# library names used by WPF/AvalonDock, as native assets for osx-arm64. The bundle also
# keeps them beside the app, where a library name is probed without a deps.json.
# They are required deployment assets, not duplicated AddIn dependencies.
win32_shims=(kernel32 user32 gdi32 dwmapi uxtheme shell32 gdiplus comdlg32 PresentationNative_cor3)
for name in "${win32_shims[@]}"; do
  shim="$src/runtimes/osx-arm64/native/$name.dll"
  if [[ ! -f "$shim" ]]; then
    echo "build-application-bundle.sh: required OpenAvalon shim not found: $shim" >&2
    exit 1
  fi
  cp -p "$shim" "$payload/$name.dll"
done

# Build the AddIn filter from only current host-owned files.  Do this after the
# shim copy, because those DLLs are also resolved from the application base
# directory, but never derive it from the payload: an existing incremental
# bundle includes prior AddIns, data and SDK files that do not belong in this
# ownership set.
host_exclude_file="$(mktemp "${TMPDIR:-/tmp}/opendevelop-addin-excludes.XXXXXX")"
trap 'rm -f "$host_exclude_file"' EXIT
{
  while IFS= read -r -d '' host_file; do
    printf '**/%s\n' "$(basename "$host_file")"
  done < <(find "$src" -type f -print0)
  for name in "${win32_shims[@]}"; do
    printf '**/%s.dll\n' "$name"
  done
} | LC_ALL=C sort -u > "$host_exclude_file"

populate_repo_payload "$payload" "$host_exclude_file"
rm -f "$host_exclude_file"
trap - EXIT

# A prior incremental bundle can retain an excluded file because the host rsync cannot use
# --delete-excluded without deleting payload roots copied above. This final, bundle-scoped pass
# also protects future copy paths: static archives are never runtime-loadable in a macOS .app.
find "$payload" -type f -name '*.a' -delete

# The host assembly list the Addin SDK reads (Sdk.targets, OpenDevelop.host-assemblies.txt next to Sdks/): the file
# names of the host's own assemblies, as the dev build writes them from SharpDevelop's TargetDir *.dll. An add-in built
# against this installed IDE drops exactly these from its output instead of carrying a second copy.
find "$payload" -maxdepth 1 -type f -name '*.dll' -exec basename {} \; | LC_ALL=C sort -u > "$payload/OpenDevelop.host-assemblies.txt"

"$script_dir/deduplicate-runtime-files.sh" "$payload"

rm -rf "$bundle_macos"
mkdir "$bundle_macos"
mv "$payload/OpenDevelop" "$bundle_macos/OpenDevelop"
for entry in "$payload"/*; do
  ln -s "../Resources/app/$(basename "$entry")" "$bundle_macos/$(basename "$entry")"
done

echo "Bundle ready: $bundle_root"
