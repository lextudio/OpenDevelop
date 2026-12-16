# Windows setup.exe and in-place updates

Status: design, with a working prototype in that repository (install, update and uninstall verified with the v5.9.8 and v6.0.0-rc2 packages). Decisions below were taken with the maintainer.

## Goal

A small `setup.exe` that unpacks `OpenDevelop-win.7z` into a folder the user picks, and the same
program later replaces an installed copy with a newer 7z, so nobody has to download and swap
archives by hand. It exists next to the 7z, which stays a supported download (issue 40, issue 56).

## Decisions

- **One signed binary, built once.** `setup.exe` is a native AOT program compiled and signed once, in
  its own repository ([lextudio/opendevelop-setup](https://github.com/lextudio/opendevelop-setup)), and copied from there. `dist.ps1` never
  rebuilds or re-signs it. Only the 7z changes per release.
- **One x64 build.** It runs on ARM64 through Windows' x64 emulation; it only unpacks and writes
  files, so no ARM64 build is needed. The payload it unpacks is the existing single x64 + ARM64 7z
  (see `dual-architecture-packaging.md`), so the download stays minimal.
- **Windows 11 only.** Setup refuses to run on Windows 10: it relies on the system `tar.exe` reading
  7z, and Windows 10 is not a supported platform.
- **The 7z is data, not part of the exe.** Appending it to a signed PE is fragile: strict
  Authenticode checks reject extra bytes after the certificate table. The exe reads the archive from
  one of:
  1. `/P <path>` on the command line;
  2. `OpenDevelop-win.7z` next to `setup.exe` (offline install);
  3. otherwise `https://github.com/lextudio/OpenDevelop/releases/latest/download/OpenDevelop-win.7z`
     (online install; the asset name is fixed by `release.yml` for exactly this kind of use).
- **Integrity.** The 7z is not signed, so each release also publishes `OpenDevelop-win.7z.sha256`
  and setup checks it before unpacking anything. Online installs fetch both files from the same
  release tag.
- **7z decoding is Windows' own `tar.exe`.** Setup runs
  `%SystemRoot%\System32\tar.exe -xf <7z> -C <folder>`; nothing is embedded. Windows 11 reads `.7z`
  natively (verified: the 422 MB v5.9.8 package extracted with it in about 45 seconds). There is no
  documented API for 7z, so the command line is the interface. There is no fallback decoder: setup
  stops with a clear message when `tar.exe` is missing or fails. Setup does not trust the tool for
  path safety: it lists the archive first (`tar.exe -tf`) and rejects any entry that would land
  outside the target.
- **Per-user by default.** The manifest is `asInvoker`; the default folder is
  `%LOCALAPPDATA%\Programs\OpenDevelop`, so no administrator rights are needed (the case in issue 56).
  A folder that needs elevation, such as `Program Files`, relaunches setup with `runas`.
- **No bundled .NET runtime.** Setup checks for the .NET 11 runtime and points to `WINDOWS.md`;
  bundling it would multiply the download.

## Installing

1. Resolve the archive (above) and verify the checksum.
2. Check the entry list, then extract into `<target>.new`.
3. Write `install.log` (the list of installed files) and copy `setup.exe` in as `Setup.exe`, which
   also serves as the uninstaller.
4. Rename the old `<target>` to `<target>.old`, then `<target>.new` to `<target>`; on any failure
   rename back. Delete `.old` last.
5. Write the registry entries (below) and create the Start Menu shortcut; a desktop shortcut is
   optional.

Files extracted by setup carry no Mark of the Web, so they do not trigger SmartScreen; only
`setup.exe` itself needs the signature.

Running setup again finds the existing install through the registry, offers its folder, and asks to
close OpenDevelop if it is running. User settings live in the user profile, not in the install
folder, so replacing the folder keeps them.

Uninstall removes only the files in `install.log`, the shortcuts and the registry keys.

## Registry

Setup records the installation under `HKCU` for a per-user install, and under `HKLM` when the user
chose a folder that needs elevation and setup runs elevated. Uninstall reads and deletes the hive it
wrote.

- `Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenDevelop`, which Settings > Apps reads:
  `DisplayName`, `DisplayVersion`, `Publisher`, `InstallLocation`, `DisplayIcon` (`OpenDevelop.exe`),
  `EstimatedSize`, `UninstallString` (`"<dir>\Setup.exe" /uninstall`), `QuietUninstallString` (the
  same with `/S`), `NoModify` and `NoRepair` set to 1.
- `Software\LeXtudio\OpenDevelop`, which the IDE and a later setup read: `InstallLocation`, `Version`
  and `InstalledBy` (`setup`). Keeping it apart from the Uninstall key means the IDE's own logic does
  not depend on a key that Windows and other tools also edit.

A re-run of setup, and the IDE's updater, trust the second key only when its `InstallLocation` still
exists and holds `Setup.exe`; otherwise they treat the install as gone.

## Updating from inside the IDE

`UpdateService` already finds a newer release (`auto-update.md`) and the status bar offers a
Download button that opens the release page. For an install made by setup, that button instead:

1. downloads `OpenDevelop-win.7z` and its `.sha256` for the new tag to a temp folder;
2. copies the installed `Setup.exe` to the temp folder (the installed copy cannot be replaced while
   it runs) and starts it with `/update /wait <ide pid> /P <archive>`;
3. the IDE exits; setup waits for that process, then runs the install steps above on the same folder
   and restarts OpenDevelop.

How the IDE knows it was installed by setup: the `Software\LeXtudio\OpenDevelop` key above, with an
install path equal to its own folder. A 7z unpacked by hand has no such key and keeps the old
behaviour (open the release page).

The same `/S` (silent) and `/D=<folder>` switches serve scripted installs.

## Open questions

- A fix to `setup.exe` itself needs a new signed build. The installed `Setup.exe` is not replaced by
  an ordinary update. Decide whether updates compare setup's own version with a minimum version
  published in the release and ask the user to download a new setup when it is too old.
- Whether `tar.exe` handles every entry type in the payload (long paths, the 256 MB dictionary on a
  small machine). Test on the minimum supported Windows 11 build before relying on it.
- Where the code-signing step runs (it uses the maintainer's hardware token), and which timestamp
  server to use.
