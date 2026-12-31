![{{TAG}} downloads](https://img.shields.io/github/downloads/lextudio/OpenDevelop/{{TAG}}/total?label={{TAG}}%20downloads&logo=github) ![All versions downloads](https://img.shields.io/github/downloads/lextudio/OpenDevelop/total?label=All%20versions%20downloads&logo=github)

{{CHANGES_HEADING}}

{{CHANGES}}

## Documentation and help

The user manual and other help are on the OpenDevelop website, [opendevelop.net](https://opendevelop.net):

- [User manual](https://opendevelop.net/manual/), with [installation](https://opendevelop.net/manual/installation) and [your first project](https://opendevelop.net/manual/first-project)
- [Troubleshooting](https://opendevelop.net/manual/troubleshooting)

## Highlight

This project relies on many important open-source projects 

- [OpenAvalon](https://github.com/lextudio/openavalon), our distribution of [LibreWPF](https://github.com/wieslawsoltes/LibreWPF/) and [LibreWinForms](https://github.com/wieslawsoltes/LibreWinForms), to run on macOS and Linux
- [DevFlow](https://github.com/lextudio/ui-labs) for WinForms, WPF, WinUI, and Uno Platform, command line tools to enable AI workflows for UI development and diagnostics

Check them out if you are migrating your own WPF/WinForms apps to such new platforms.

## Known issues

- On all supported OS, .NET 11 runtime is needed for the executable to run. Creating or building a .NET 10 project also needs a .NET 10 SDK selected in Tools > Options > .NET SDK.
- On Windows 11, the easiest way to install is `OpenDevelop-setup.exe`, which downloads and installs the latest release and updates it later. If you extract `OpenDevelop-win.7z` yourself, use `OpenDevelop.exe` to launch the x64 build, and `OpenDevelopARM64.exe` to launch the ARM64 build. Please read [the troubleshooting guide](https://github.com/lextudio/OpenDevelop/blob/master/WINDOWS.md) if it does not start.
- On macOS, open the disk image and drag OpenDevelop to the Applications folder. The app is signed with our Developer ID and notarized by Apple.
- On Linux, Ubuntu 26.04 or newer is officially supported, and other distributions are best effort. Please read [the troubleshooting guide](https://github.com/lextudio/OpenDevelop/blob/master/LINUX.md) for more details.

{{FULL_CHANGELOG}}
