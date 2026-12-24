# Windows setup.exe and in-place updates

Status: design, with a working command-line prototype in
[lextudio/opendevelop-setup](https://github.com/lextudio/opendevelop-setup) (install, update and uninstall
verified with the v5.9.8 and v6.0.0-rc2 packages). The user interface, the download and the elevation
flow below are not built yet.

## Goal

A small signed `setup.exe` with a window: it downloads the latest OpenDevelop, asks where to install it,
and installs it. The same program later updates an installed copy, so nobody has to download and swap
archives by hand. `OpenDevelop-win.7z` stays a supported download for people who prefer it (issue 40,
issue 56), but there is no offline installer package.

## Decisions

- **One signed binary, built once.** `setup.exe` is a native AOT program compiled and signed once, in
  its own repository, and copied from there. `dist.ps1` never rebuilds or re-signs it. Only the 7z
  changes per release.
- **One x64 build.** It runs on ARM64 through Windows' x64 emulation; it only downloads and writes
  files. The payload is the existing single x64 + ARM64 7z (see `dual-architecture-packaging.md`).
- **Windows 11 only.** Setup refuses to run on Windows 10: it relies on the system `tar.exe` reading 7z.
- **Online by default.** Setup downloads the release; with no internet connection it reports that it needs
  one and stops. The project ships no offline package; a user makes one with `/layout` (below). (`/P <archive>` remains for tests and scripts.)
- **The 7z is data, never part of the exe.** Appending it to a signed PE is fragile: strict
  Authenticode checks reject extra bytes after the certificate table.
- **Release assets** (fixed names, see `.github/workflows/release.yml`): `OpenDevelop-setup.exe` and `OpenDevelop-win.7z`.
  The signed `setup.exe` is committed as `build/windows/setup/OpenDevelop-setup.exe` (its README records the source commit
  and hashes); `release.yml` refuses a file without a valid, timestamped Authenticode signature and attaches it unchanged.
  It never builds or signs it. There is no checksum file.
- **Integrity.** The 7z is not signed, so setup checks it against the SHA-256 digest GitHub reports for the release asset
  (`digest` in the releases API and in `gh release view --json assets`; verified equal to the local hash of v5.9.8). The
  digest comes from the same API call that finds the release, so no extra file is needed.
- **7z decoding is Windows' own `tar.exe`** (`%SystemRoot%\System32\tar.exe -xf <7z> -C <folder>`);
  nothing is embedded. Setup lists the archive first (`tar.exe -tf`) and rejects any entry that would
  land outside the target. There is no fallback decoder: a missing or failing `tar.exe` is an error.
- **No bundled .NET runtime.** Setup checks for the .NET 11 runtime and points to `WINDOWS.md`.

## User interface

A single window that is Windows' own TaskDialog, navigated through three pages (choose, progress, done) with `TDM_NAVIGATE_PAGE`; no UI framework. It looks like a system dialog, scales with DPI, follows the user's theme and exposes its controls to UI Automation, so screen readers see the text, check box and buttons. The folder picker is the system `IFileOpenDialog`, called through its COM vtable because the interop runtime is not available in AOT. A plain Win32 window with hand-made controls was measured at 0.84 MB and MewUI at 3.5 to 3.8 MB; TaskDialog adds almost nothing to the plain-Win32 size. ProGPU would add more than 100 MB of native libraries and a GPU dependency, and WPF and WinForms cannot be AOT-compiled. The size of `setup.exe` is dominated by `HttpClient` and JSON (about 3 MB), not by the UI. Steps:

1. **Version.** Setup asks GitHub for the latest release and shows its version. The default is what GitHub calls
   the latest release. From v6.0.0-rc8 on that includes release candidates (`v6.0.0-rcN`), which are published as
   regular releases; a checkbox "Include pre-releases" picks the newest release including those marked as
   pre-releases on GitHub (up to v6.0.0-rc7). If the request fails, setup shows "An internet connection is required" and offers
   Retry and Cancel.
2. **Folder.** Default `%LOCALAPPDATA%\Programs\OpenDevelop`, with Browse. A folder the user can write
   to starts the installation directly, with no elevation. A folder that needs administrator rights
   (`Program Files`, anything under `%SystemRoot%`, or any folder setup cannot create files in) marks the
   Install button with the UAC shield.
3. **Progress.** Download with a percentage, checksum, extraction, registration. Cancel removes the
   `.new` folder and leaves any existing installation untouched.
4. **Done.** Offers "Start OpenDevelop".

Silent switches serve scripts: `/S`, `/D=<folder>`, `/T <tag>` (a specific release, including a
pre-release; the default is GitHub's latest one) and `/prerelease` (newest including pre-releases).

## Finding and downloading the release

GitHub limits anonymous API requests to 60 an hour per address, which a shared office or lab address
can exhaust. Setup therefore prefers the GitHub CLI when the user has it:

1. Look for `gh.exe` on `PATH`, then in `%ProgramFiles%\GitHub CLI`. Run `gh auth status`; only a
   signed-in `gh` counts. Setup never reads or stores the user's token: it only runs `gh`.
2. With a usable `gh`, setup resolves the release with `gh release view` (GitHub's latest) or
   `gh release list` (newest including pre-releases) against `lextudio/OpenDevelop`, and downloads with
   `gh release download <tag> --pattern OpenDevelop-win.7z* --dir <temp>`. The progress page says
   "Downloading with GitHub CLI". The tag is checked against `v<number>.<number>.<number>[-suffix]`
   before it is put on a command line.
3. Without `gh`, or when `gh` is not signed in or fails, setup falls back to anonymous HTTPS: the releases API
   (`releases/latest`, `releases/tags/<tag>` or the newest entry of `releases`) names the release and gives the digest, and the
   asset itself is downloaded from its `browser_download_url`. Only the API call is rate limited (60 an hour per address); if
   it is, the error says so and mentions that signing in to `gh` avoids the limit.

Resolving and downloading happen before any elevation, in the user's own process (see below), so the
elevated process only receives a verified local file.

## Offline installs: `/layout`

Like Visual Studio's `--layout`, a machine with internet access prepares the files for a machine
without it. The project ships no offline package; the user makes one:

``` powershell
setup.exe /layout D:\od-offline                   # a folder, the latest release
setup.exe /layout D:\od-offline.zip /prerelease   # a zip, newest including pre-releases
setup.exe /layout D:\od-offline /T v6.0.0-rc4     # one specific release
```

Layout mode downloads the release's `OpenDevelop-win.7z`, checks it against GitHub's digest, and writes the
result next to a copy of the signed `setup.exe`:

```
od-offline\
  setup.exe                 (unchanged copy, signature intact)
  OpenDevelop-win.7z
  layout.json               (tag, version, SHA-256 of the 7z)
```

A target that ends in `.zip` is written as a stored (uncompressed) zip of the same three files, since
the 7z is already compressed. Running `/layout` again on an existing folder refreshes it to the newer
release.

On the offline machine the user unpacks the zip and runs `setup.exe`. When `layout.json` and the 7z sit
next to it, setup uses them instead of downloading: the version page says "Installing from an offline
layout (version X)", the 7z is checked against `layout.json`, and every other step is the same,
including the folder choice and elevation. Without a layout, setup still needs the internet. The
checksum in `layout.json` catches a damaged copy, not a tampered one: it is not signed, so treat a
layout like any downloaded archive.

## Elevation

Setup starts `asInvoker` and decides after step 2. For a folder that needs administrator rights it
relaunches itself with `ShellExecute` verb `runas` (the UAC prompt), passing the choices made so far
(`/D`, `/T`, `/machine`), and the elevated process only installs: the download already happened in the user's own process, so `gh` (which is signed in as that user, not as the administrator) works and nothing is downloaded with administrator rights. The elevated process gets the verified archive with `/P`. If the user
declines the prompt, setup returns to step 2. The first window closes once the elevated one has started.

## Installing

1. Resolve the release, download the 7z, verify it against the release's digest.
2. Check the entry list, then extract into `<target>.new`.
3. Write `install.log` (the list of installed files) and copy `setup.exe` in as `Setup.exe`, which also
   serves as the uninstaller.
4. Rename the old `<target>` to `<target>.old`, then `<target>.new` to `<target>`; on any failure
   rename back. Delete `.old` last.
5. Write the registry entries and shortcuts (below).

Files extracted by setup carry no Mark of the Web, so they do not trigger SmartScreen; only
`setup.exe` itself needs the signature. Running setup again finds the existing installation through the
registry, offers its folder, and asks to close OpenDevelop if it is running. User settings live in the
user profile, not in the install folder, so replacing the folder keeps them.

## Registry and shortcuts: which hive

What is written depends on how the installation was made, and each case reads and removes only its own:

| install | hive | Start Menu shortcut |
|---|---|---|
| user folder, no elevation | `HKCU` | per user (`%APPDATA%\Microsoft\Windows\Start Menu\Programs`) |
| system folder, elevated | `HKLM` | all users (`%ProgramData%\Microsoft\Windows\Start Menu\Programs`) |

A 64-bit setup writes the native 64-bit keys in both cases. The keys are:

- `Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenDevelop`, which Settings > Apps reads:
  `DisplayName`, `DisplayVersion`, `Publisher`, `InstallLocation`, `DisplayIcon` (`OpenDevelop.exe`),
  `EstimatedSize`, `UninstallString` (`"<dir>\Setup.exe" /uninstall`), `QuietUninstallString` (the same
  with `/S`), `NoModify` and `NoRepair` set to 1.
- `Software\LeXtudio\OpenDevelop`, which the IDE and a later setup read: `InstallLocation`, `Version`,
  `InstalledBy` (`setup`), `Machine` (0 or 1) and `Channel` (`prerelease` when the box was ticked, otherwise `stable`, also for a
  release candidate).

Readers look at `HKCU` first and then `HKLM`, and trust a key only when its `InstallLocation` still holds
`Setup.exe`; otherwise they treat that installation as gone. Uninstall and update find the hive from the
key they read and ask for elevation again when it is `HKLM`: uninstalling or updating a system-folder
installation shows the UAC prompt, a user-folder one does not. Uninstall removes only the files in
`install.log`, the shortcuts and the keys of its own hive.

## Updating from inside the IDE

`UpdateService` already finds a newer release (`auto-update.md`) and the status bar offers a Download
button that opens the release page. For an install made by setup, that button instead:

1. downloads `OpenDevelop-win.7z` for the new tag, verified against its digest, to a temp folder (the `Channel`
   value tells whether to consider pre-releases);
2. copies the installed `Setup.exe` to the temp folder (the installed copy cannot be replaced while it
   runs) and starts it with `/update /wait <ide pid> /P <archive>`, which elevates itself when `Machine`
   is 1;
3. the IDE exits; setup waits for that process, then runs the install steps on the same folder and
   restarts OpenDevelop.

How the IDE knows it was installed by setup: the `Software\LeXtudio\OpenDevelop` key, with an install
path equal to its own folder. A 7z unpacked by hand has no such key and keeps the old behaviour (open
the release page).

## Open questions

- Whether MewUI is accessible enough for an installer: screen readers (UI Automation), keyboard navigation, high DPI and IME input. Check before building the wizard; if it falls short, the fallback is plain Win32 controls.
- A fix to `setup.exe` itself needs a new signed build. The installed `Setup.exe` is not replaced by an
  ordinary update. Decide whether updates compare setup's own version with a minimum version published in
  the release and ask the user to download a new setup when it is too old.
- `releases/latest` ignores releases marked as pre-releases, so the pre-release choice needs the releases list API
  (anonymous requests are rate limited to 60 an hour) or the `releases.atom` feed.
- Whether `tar.exe` handles every entry type in the payload (long paths, the 256 MB dictionary on a small
  machine). Test on the minimum supported Windows 11 build before relying on it.
- Where the code-signing step runs (it uses the maintainer's hardware token), and which timestamp server
  to use.
