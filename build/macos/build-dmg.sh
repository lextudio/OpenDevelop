#!/usr/bin/env bash

set -euo pipefail

if [[ $# -lt 2 || $# -gt 3 ]]; then
  echo "Usage: $0 <app-path> <output-dmg> [background-image]"
  exit 1
fi

app_path="$1"
output_dmg="$2"
background_image="${3:-images/social.png}"
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if [[ ! -d "$app_path" ]]; then
  echo "App bundle not found: $app_path"
  exit 1
fi

if [[ -n "$background_image" && ! -f "$background_image" ]]; then
  echo "Background image not found: $background_image"
  exit 1
fi

app_name="$(basename "$app_path")"
app_noext="${app_name%.app}"
volume_name="$app_noext"

stage_dir="$(mktemp -d -t opendevelop-dmg-stage.XXXXXX)"
rw_dmg="$(mktemp -u -t opendevelop-dmg-rw.XXXXXX).dmg"
detach_device=""

cleanup() {
  if [[ -n "$detach_device" ]]; then
    for _ in {1..6}; do
      if hdiutil detach "$detach_device" -quiet >/dev/null 2>&1; then
        break
      fi
      sleep 1
    done
  fi

  rm -rf "$stage_dir" >/dev/null 2>&1 || true
  rm -f "$rw_dmg" >/dev/null 2>&1 || true
}
trap cleanup EXIT

# ditto preserves hard links created while deduplicating the application bundle. `cp -R` expands
# every linked runtime assembly back into a private copy and would discard the space reduction.
ditto "$app_path" "$stage_dir/$app_name"
ln -s /Applications "$stage_dir/Applications"

has_background=0
layout_width=980
layout_height=640
app_icon_x=120
apps_icon_x=360
icons_y=500
icon_size=84
stage_background=""

if [[ -f "$background_image" ]]; then
  mkdir -p "$stage_dir/.background"
  stage_background="$stage_dir/.background/background.png"

  width_raw="$(sips -g pixelWidth "$background_image" 2>/dev/null | awk '/pixelWidth/ {print $2}')"
  height_raw="$(sips -g pixelHeight "$background_image" 2>/dev/null | awk '/pixelHeight/ {print $2}')"

  if [[ "$width_raw" =~ ^[0-9]+$ && "$height_raw" =~ ^[0-9]+$ ]]; then
    max_w=920
    max_h=580

    w_scaled=$width_raw
    h_scaled=$height_raw

    if (( w_scaled > max_w )); then
      h_scaled=$(( h_scaled * max_w / w_scaled ))
      w_scaled=$max_w
    fi

    if (( h_scaled > max_h )); then
      w_scaled=$(( w_scaled * max_h / h_scaled ))
      h_scaled=$max_h
    fi

    (( w_scaled < 820 )) && w_scaled=820
    (( h_scaled < 410 )) && h_scaled=410

    layout_width=$w_scaled
    layout_height=$h_scaled
  fi

  # Place the two icons inside the light panel of social.png. 10%/30% rather than the 15%/25% of the
  # SharpDevelop-era layout: that left 8px between the two 84px slots, while the wider spacing leaves
  # ~100px, which is the room the drag arrow needs to sit between them.
  # Finder will not keep an icon centre left of ~105px (measured with the 15-char "OpenDevelop.app"
  # label): asked for x=92 it stored 105 and shifted the Applications slot with it, so the arrow
  # drawn for 92/276 sat on top of the app icon. 12% (110px at 920) stays clear of that clamp.
  app_icon_x=$(( layout_width * 12 / 100 ))
  apps_icon_x=$(( layout_width * 30 / 100 ))
  icons_y=$(( layout_height * 80 / 100 ))
  # Finder draws a label under each icon, so the cell - not just the icon - has to fit the window.
  bottom_inset=60
  (( icons_y > layout_height - bottom_inset )) && icons_y=$(( layout_height - bottom_inset ))
  # What Finder stores for "set position" is 20px lower than what it was asked for (measured in the
  # image's .DS_Store: asked y=368 and y=230, stored 388 and 250). icons_y stays the visual row the
  # arrow is drawn on; this offset is only subtracted from the Finder request.
  finder_y_offset=20

  if sips -z "$layout_height" "$layout_width" "$background_image" --out "$stage_background" >/dev/null 2>&1; then
    has_background=1
    # The arrow is drawn here, not in the icon-position block above: it only makes sense on a
    # background that has already reached window size, and the cp fallback below leaves the image at
    # its source resolution, where these window-space coordinates would point somewhere else.
    if command -v pwsh >/dev/null 2>&1; then
      pwsh -NoProfile "$script_dir/draw-dmg-arrow.ps1" "$stage_background" "$app_icon_x" "$apps_icon_x" "$icons_y" "$icon_size" \
        || echo "Warning: could not draw the drag arrow; continuing without it."
    else
      echo "Warning: pwsh not found; the DMG background will have no drag arrow."
    fi
  else
    cp "$background_image" "$stage_background"
    has_background=1
  fi
fi

echo "Creating writable DMG: $rw_dmg"
# Not "hdiutil create -srcfolder": that copies the folder through a temporary volume it mounts and
# unmounts by itself, and with a 1.5 GB app that internal unmount regularly loses a race with
# Spotlight and fails with "Resource busy" (measured: twice in a row, then success on the third
# try; a release run failed all three). We mount the image for the Finder layout anyway, so create
# a blank image, mount it once, copy into it, and lay it out in that same mount.
content_mb="$(du -sm "$stage_dir" | awk '{print $1}')"
image_mb=$(( content_mb + content_mb / 5 + 64 ))
hdiutil create -size "${image_mb}m" -fs HFS+ -volname "$volume_name" -type UDIF -layout SPUD -ov "$rw_dmg" >/dev/null

echo "Copying app into the image"
attach_output="$(hdiutil attach -readwrite -noverify -noautoopen "$rw_dmg")"
detach_device="$(awk '/^\/dev\// {print $1; exit}' <<< "$attach_output")"
mount_point="$(grep -o '/Volumes/.*' <<< "$attach_output" | tail -1)"

if [[ -z "$detach_device" || -z "$mount_point" ]]; then
  echo "Unable to determine mounted DMG device: $attach_output"
  exit 1
fi

# Keep Spotlight off the image while it is being filled and laid out.
mdutil -i off "$mount_point" >/dev/null 2>&1 || true
ditto "$stage_dir" "$mount_point"
# Finder addresses the disk by its mounted name, which is "OpenDevelop 1" when a volume named
# OpenDevelop is already mounted - use what was actually mounted, not the requested name.
finder_disk="$(basename "$mount_point")"

echo "Applying Finder window layout"
if command -v osascript >/dev/null 2>&1; then
  # Finder bounds include window chrome; add padding to avoid scroll bars.
  window_padding_w=24
  window_padding_h=62
  window_width=$(( layout_width + window_padding_w ))
  window_height=$(( layout_height + window_padding_h ))

  applescript=$(cat <<EOF
tell application "Finder"
  tell disk "$finder_disk"
    open
    tell container window
      set current view to icon view
      set toolbar visible to false
      set pathbar visible to false
      set statusbar visible to false
      set bounds to {120, 120, $((120 + window_width)), $((120 + window_height))}
    end tell
    set viewOptions to the icon view options of container window
    set arrangement of viewOptions to not arranged
    set icon size of viewOptions to $icon_size
    set text size of viewOptions to 14
EOF
)

  if [[ "$has_background" -eq 1 ]]; then
    applescript+=$'\n'"    set background picture of viewOptions to file \".background:background.png\""
  fi

  applescript+=$'\n'"    try"
  applescript+=$'\n'"      set position of item \"$app_name\" of container window to {$app_icon_x, $((icons_y - finder_y_offset))}"
  applescript+=$'\n'"    end try"
  applescript+=$'\n'"    try"
  applescript+=$'\n'"      set position of item \"Applications\" of container window to {$apps_icon_x, $((icons_y - finder_y_offset))}"
  applescript+=$'\n'"    end try"
  applescript+=$'\n'"    update without registering applications"
  applescript+=$'\n'"    delay 1"
  applescript+=$'\n'"    close"
  applescript+=$'\n'"    open"
  applescript+=$'\n'"    delay 1"
  applescript+=$'\n'"  end tell"
  applescript+=$'\n'"end tell"

  if ! osascript -e "$applescript" >/dev/null 2>&1; then
    echo "Warning: could not fully apply Finder layout; continuing."
  fi
fi

# A volume mounted read-write gets an FSEvents log; -srcfolder images never carried one.
rm -rf "$mount_point/.fseventsd" >/dev/null 2>&1 || true

# Finder can keep the volume busy for a few seconds after the layout script closes its window.
for _ in {1..10}; do
  if hdiutil detach "$detach_device" -quiet >/dev/null 2>&1; then
    detach_device=""
    break
  fi
  sleep 1
done

if [[ -n "$detach_device" ]]; then
  echo "Detach still busy; forcing: $detach_device"
  if detach_err="$(hdiutil detach "$detach_device" -force 2>&1)"; then
    detach_device=""
  else
    echo "$detach_err"
  fi
fi

if [[ -n "$detach_device" ]]; then
  echo "Failed to detach DMG device: $detach_device"
  exit 1
fi

mkdir -p "$(dirname "$output_dmg")"
echo "Creating compressed DMG: $output_dmg"
hdiutil convert "$rw_dmg" -format UDZO -ov -o "$output_dmg" >/dev/null

if [[ ! -f "$output_dmg" && -f "${output_dmg}.dmg" ]]; then
  mv "${output_dmg}.dmg" "$output_dmg"
fi

if [[ ! -f "$output_dmg" ]]; then
  echo "Failed to produce DMG at: $output_dmg"
  exit 1
fi

echo "DMG created: $output_dmg"
