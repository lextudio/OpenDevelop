#!/usr/bin/env bash
#
# What a hosted Ubuntu runner needs before OpenDevelop can build or start on it. Shared by ci.yml (Linux build and
# lanes) and release.yml (Linux packaging), so the two never disagree about the Linux environment.
#
#   bash .github/ci/install-linux-prerequisites.sh [--reclaim-disk] [--display]
#
# --reclaim-disk  The x64 payload build once died with the runner's own "No space left on device" while the arm64 job on
#                 the same commit passed: the image's free space, not the product. The images ship multi-gigabyte caches
#                 no build here uses; drop them and print the numbers so a future space problem is visible.
# --display       Xvfb and the native libraries the IDE needs to open a window. The hosted runners have no GPU, and
#                 wgpu-native needs a graphics backend to create the window surface: without a Vulkan loader and a
#                 software driver (Mesa's lavapipe) it has no instance at all and aborts with SIGABRT (status 134) at
#                 wgpuInstanceCreateSurface.
set -euo pipefail

reclaim=0
display=0
for argument in "$@"; do
  case "$argument" in
    --reclaim-disk) reclaim=1 ;;
    --display) display=1 ;;
    *) echo "unknown option: $argument" >&2; exit 2 ;;
  esac
done

if [[ "$reclaim" == 1 ]]; then
  df -h /
  sudo rm -rf /usr/local/lib/android /opt/ghc /opt/hostedtoolcache/CodeQL || true
  sudo apt-get clean || true
  df -h /
fi

if [[ "$display" == 1 ]]; then
  # Only Ubuntu's own archive is needed. The image also lists packages.microsoft.com, which has answered 403 and made
  # the whole update fail (run 49192557534); drop that source and retry once rather than fail the job.
  if ! sudo apt-get update; then
    grep -rlE 'packages\.microsoft\.com' /etc/apt/sources.list /etc/apt/sources.list.d 2>/dev/null | xargs -r sudo rm -f || true
    sudo apt-get update
  fi
  # The GTK designer needs the GTK 4/libadwaita runtime, the development packages' XML GIR
  # metadata to validate and instantiate controls, glib-compile-resources for project .gresource
  # manifests, and Blueprint's compiler for the .blp compile/decompile/language-server journey.
  # ubuntu-latest happens to include most of these, but the native Ubuntu ARM64 image does not;
  # install the complete toolchain explicitly so designer lanes do not depend on image drift.
  # libglfw3: the LibreWinForms designer child (FormsDesigner.Host) creates its windows with Silk.NET over GLFW. It ships
  # its own libglfw.so.3, but GLFW dlopens the X11 client libraries (libXrandr, libXinerama, libXcursor, libXi, ...) at
  # init, and without them every window fails with "Couldn't find a suitable window platform (GlfwPlatform - not
  # applicable)". The system package pulls exactly those in; LibreWinForms' own CI installs it for the same reason.
  # xdotool, x11-utils (xwininfo), xinput: diagnostics only. When a native XTest press never reaches the IDE window, the
  # integration tests report the pointer position, the window under it and the X window tree
  # (OpenDevelopAppFixture.X11PointerDiagnostics), and the XI2 button events with the window the server delivered them to
  # (OpenDevelopAppFixture.StartX11EventMonitor, xinput test-xi2 --root).
  sudo apt-get install -y libglfw3 xvfb xdotool x11-utils xinput libgtk-3-0 libgtk-4-1 libadwaita-1-0 libgtk-4-dev libadwaita-1-dev libglib2.0-dev-bin blueprint-compiler libx11-xcb1 libxkbcommon0 libgl1 libvulkan1 mesa-vulkan-drivers

  # The script and web debugging journeys (integration-web) skip without tsc or a Chromium-family browser. The x64
  # image has Chrome; the native Ubuntu ARM64 image has neither, and Google ships no Linux ARM64 Chrome while Ubuntu's
  # chromium is a snap. Playwright's Chromium build covers linux-arm64, and ChromiumExecutableLocator looks in
  # /usr/bin, so link it there. Both steps are best-effort: a failure leaves the journeys skipping, as before.
  if command -v npm >/dev/null 2>&1 && ! command -v tsc >/dev/null 2>&1; then
    sudo npm install -g typescript || echo "::warning::could not install typescript; the TypeScript journey will skip"
  fi
  have_browser=0
  for b in google-chrome google-chrome-stable chromium chromium-browser microsoft-edge; do
    [[ -e "/usr/bin/$b" ]] && have_browser=1
  done
  if [[ "$have_browser" == 0 ]] && command -v npx >/dev/null 2>&1; then
    if npx -y playwright@1 install --with-deps chromium; then
      chrome=$(find "$HOME/.cache/ms-playwright" -path '*chromium-*' -type f \( -name chrome -o -name chromium \) -perm -u+x 2>/dev/null | head -n 1 || true)
      if [[ -n "$chrome" ]]; then
        sudo ln -sf "$chrome" /usr/bin/chromium
        echo "Linked Playwright Chromium $chrome as /usr/bin/chromium"
        # Ubuntu 24.04 lets only programs with an AppArmor profile create the user namespace of Chromium's sandbox. Chrome's
        # package installs one; Playwright's build has none and exits at once ("No usable sandbox!").
        sudo sysctl -w kernel.apparmor_restrict_unprivileged_userns=0 || echo "::warning::could not allow Chromium's sandbox; the browser journeys may fail"
      else
        echo "::warning::Playwright installed Chromium but no executable was found; the browser journeys will skip"
      fi
    else
      echo "::warning::could not install Playwright Chromium; the browser journeys will skip"
    fi
  fi
fi
