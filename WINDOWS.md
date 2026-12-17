Launching OpenDevelop on Windows
================================

The Windows package is one `OpenDevelop-win.7z` for x64 and ARM64. To install without setup.exe, extract it and run
`OpenDevelop.exe` on x64, or `OpenDevelopARM64.exe` on ARM64. Windows 11 extracts `.7z` natively;
older Windows needs [7-Zip](https://www.7-zip.org/). Extract to a folder you can write to, and keep
the launcher next to the rest of the files: it refuses to start when `OpenDevelop.dll` is not in its
own folder. The rest of this page lists what usually goes wrong first.

Install with setup.exe
----------------------

On Windows 11 the easiest way is `OpenDevelop-setup.exe`, a small signed program on the release page (the link
`releases/latest/download/OpenDevelop-setup.exe` always points to the newest one). It needs an internet connection and
does the following:

- Finds the latest release on GitHub, or the newest pre-release when you tick the box, and shows its version.
- Downloads `OpenDevelop-win.7z` and checks it against the SHA-256 digest GitHub reports for that file. If the GitHub CLI
  (`gh`) is installed and signed in, it is used, which avoids GitHub's anonymous rate limit.
- Asks for the folder, by default `%LOCALAPPDATA%\Programs\OpenDevelop`. A folder in your profile needs no administrator
  rights; a folder such as `Program Files` shows the Windows permission prompt, and the installation is then for all users.
- Unpacks it, and lists the installation in **Settings > Apps** so that Windows can remove it. Running `setup.exe` again
  updates the installation in place; your settings are kept.

It does not install the .NET runtime or an SDK: it warns when the runtime is missing, and the sections below apply.
For scripts, `setup.exe /S /D D:\OpenDevelop` installs silently, `/prerelease` takes the newest pre-release, `/T v6.0.0`
takes one release, and `setup.exe /uninstall` removes it. Without internet access, use the 7z described next.

Missing .NET Runtime
--------------------

Current builds are framework-dependent and need the **.NET 11 Desktop Runtime** of the same
architecture as the launcher you started; check the release notes for older releases. When none is
found, Windows offers to download it. Check what is installed with,

``` powershell
dotnet --list-runtimes
```

Install the runtime from https://dotnet.microsoft.com/download/dotnet/11.0. Running a launcher of one
architecture needs the runtime of that architecture (an x64 launcher on an ARM64 machine needs the
x64 runtime).

Running without administrator rights
------------------------------------

The runtime does not have to be installed. Download the **.NET Desktop Runtime** binaries as a zip
from the same page, extract them to a folder you can write to, for example `D:\dotnet` (it must
contain `dotnet.exe`, `host\` and `shared\`), and start OpenDevelop with `DOTNET_ROOT` set for that
one process. A `start.cmd` placed next to `OpenDevelop.exe` does it without touching any system or
user setting:

``` bat
@echo off
set "DOTNET_ROOT=D:\dotnet"
set "DOTNET_ROOT_X64=D:\dotnet"
start "" "%~dp0OpenDevelop.exe" %*
```

On ARM64 use `DOTNET_ROOT_ARM64` (or plain `DOTNET_ROOT`) and `OpenDevelopARM64.exe`. Always start
OpenDevelop through this script, not by double-clicking the exe.

This was verified with the launcher: with `DOTNET_ROOT` set, both the launcher and the process it
starts load the runtime from that folder, and without it they use the machine-wide install. A runtime
placed next to `OpenDevelop.exe` without `DOTNET_ROOT` is not found.

Building projects needs an SDK
------------------------------

The runtime is enough to start the IDE. Creating, restoring and building projects needs a .NET SDK,
and OpenDevelop uses only the one chosen in **Tools > Options > .NET SDK**. For a machine without
administrator rights, extract an SDK zip the same way and select that folder there. A .NET 10
project needs a .NET 10 SDK.

Windows blocks or warns about the download
------------------------------------------

Files taken from a downloaded archive may carry the "from the internet" mark, and SmartScreen can
show a warning on first start. Remove the mark from the whole folder before the first start:

``` powershell
Get-ChildItem -Recurse D:\OpenDevelop | Unblock-File
```

Packaged WinUI projects need Developer Mode
-------------------------------------------

Starting a packaged (MSIX) WinUI project registers the app on your account, which Windows allows only
with **Settings > System > For developers > Developer Mode** on. See
[packaged-winui-launch.md](doc/technotes/packaged-winui-launch.md) for what is supported.
