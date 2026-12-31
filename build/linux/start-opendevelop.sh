#!/usr/bin/env bash
# Starts OpenDevelop with a .NET that is installed on this computer. The Linux archive carries this script as OpenDevelop
# (build-application-payload.sh). A program started from the desktop does not get what a shell's profile adds to PATH, so the
# usual folders are tried too. Without a .NET that can run OpenDevelop, it says what to install.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# Only the test sets this: the folder that takes the place of / for the folders of the system.
system="${OPENDEVELOP_START_SYSTEM_ROOT:-}"

folders=("${DOTNET_ROOT:-}")
on_path="$(command -v dotnet || true)"
if [[ -n "$on_path" ]]; then on_path="$(dirname "$(readlink -f "$on_path")")"; fi
folders+=("$on_path")
if [[ -r "$system/etc/dotnet/install_location" ]]; then folders+=("$system$(head -n 1 "$system/etc/dotnet/install_location")"); fi
folders+=("$system/usr/lib/dotnet" "$system/usr/share/dotnet" "$system/usr/local/share/dotnet" "$system/var/snap/dotnet/common/dotnet" "${HOME:-}/.dotnet")

# A folder with an SDK goes first: OpenDevelop loads and builds projects with the SDK of the .NET that runs it.
root='' without_sdk='' unusable=''
for folder in "${folders[@]}"; do
  [[ -n "$folder" && -x "$folder/dotnet" ]] || continue
  # Released versions only: a preview of 11.0 does not run a program made for 11.0.
  if ! grep -Eq '^Microsoft\.NETCore\.App 11\.[0-9.]+ ' <<<"$("$folder/dotnet" --list-runtimes 2>/dev/null || true)"; then
    unusable="${unusable:-$folder}"
  elif ! grep -Eq '^1[01]\.' <<<"$("$folder/dotnet" --list-sdks 2>/dev/null || true)"; then
    without_sdk="${without_sdk:-$folder}"
  else
    root="$folder"
    break
  fi
done
root="${root:-$without_sdk}"

if [[ -n "$root" ]]; then
  # The programs that OpenDevelop starts have to find the same .NET.
  if [[ "$root" != "$on_path" ]]; then export DOTNET_ROOT="$root" PATH="$root:$PATH"; fi
  exec "$root/dotnet" "$here/OpenDevelop.dll" "$@"
fi

message="OpenDevelop needs the .NET 11 SDK, which was not found on this computer."
if [[ -n "$unusable" ]]; then message+="
The .NET in $unusable has no .NET 11 runtime."; fi
message+="

On Ubuntu 26.04, run these commands in a terminal:

sudo add-apt-repository ppa:dotnet/backports
sudo apt update
sudo apt install dotnet-sdk-11.0

Then start OpenDevelop again. For other ways to install .NET, see
https://github.com/lextudio/OpenDevelop/blob/master/LINUX.md"
printf '%s\n' "$message" >&2

# Started from the desktop, nobody sees the text above.
if [[ ! -t 2 && -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]]; then
  if command -v zenity >/dev/null; then zenity --error --title=OpenDevelop --no-markup --width=560 --text="$message" || true
  elif command -v kdialog >/dev/null; then kdialog --title OpenDevelop --error "$message" || true
  elif command -v notify-send >/dev/null; then notify-send --app-name=OpenDevelop OpenDevelop "$message" || true
  fi
fi
exit 1
