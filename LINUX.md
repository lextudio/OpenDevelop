Launching OpenDevelop on Linux
==============================

Linux support is new: the tar.xz is built and smoke-tested on x64 and ARM64 runners, but it is the
least exercised platform. If something below does not match Ubuntu, please open an
issue at https://github.com/lextudio/OpenDevelop/issues.

Supported distributions
-----------------------

**Ubuntu 26.04 (glibc 2.43) or newer** is officially supported, on both x64 and ARM64. OpenDevelop is built and tested there.

All other distributions are **best effort**: with glibc 2.43 or newer OpenDevelop may run, but we do not test it there and do
not promise repairs. If a fault also occurs on Ubuntu, say so in your report.

The native renderer
library (`libprogpu_native.so`) is built on GitHub's `ubuntu-latest` image, currently Ubuntu 26.04, and
the x64 build refuses to load on an older distribution with

``` text
libm.so.6: version `GLIBC_2.43' not found (required by .../libprogpu_native.so)
```

CI and the release workflow run on the same images, so the baseline moves with `ubuntu-latest`.

Extract the archive and run one of,

``` sh
tar -xf OpenDevelop-linux-x64.tar.xz
./OpenDevelop-linux-x64/OpenDevelop
```

`OpenDevelop` is a small script that looks for a suitable .NET and runs `dotnet OpenDevelop.dll` with it. If it finds none, it
says what to install. The rest of this page lists what usually goes wrong first.

.NET 11 SDK
-----------

OpenDevelop runs on the **.NET 11 runtime** and needs an SDK to load and build projects. The .NET 11 SDK contains both. Check the
release notes for what older releases need.

**Ubuntu 26.04** has .NET 11 only in the [.NET backports archive](https://launchpad.net/~dotnet/+archive/ubuntu/backports), not in
its own packages:

``` sh
sudo add-apt-repository ppa:dotnet/backports
sudo apt update
sudo apt install dotnet-sdk-11.0
```

**Ubuntu 26.10 and newer** have it in their own packages: `sudo apt install dotnet-sdk-11.0`.

**Without administrator rights**, or on another distribution, Microsoft's script installs it into your home folder:

``` sh
curl -sSL https://dot.net/v1/dotnet-install.sh -o ~/dotnet-install.sh
chmod +x ~/dotnet-install.sh
~/dotnet-install.sh --channel 11.0 --install-dir ~/.dotnet
```

OpenDevelop looks for .NET in this order, and takes the first one with a .NET 11 runtime and an SDK:

1. the folder in `DOTNET_ROOT`
2. the `dotnet` on `PATH`
3. the folder named in `/etc/dotnet/install_location`
4. `/usr/lib/dotnet`, `/usr/share/dotnet`, `/usr/local/share/dotnet`, the folder of the .NET snap, and `~/.dotnet`

To use a .NET in another folder, set `DOTNET_ROOT`:

``` sh
DOTNET_ROOT=/opt/dotnet ./OpenDevelop
```

`dotnet --list-runtimes` and `dotnet --list-sdks` show what is installed. A preview of .NET 11 does not count.

Missing native libraries
------------------------

The window and the docking layout need X11, xkbcommon, GLFW and OpenGL:

``` sh
sudo apt-get install -y libx11-xcb1 libxkbcommon0 libgl1
```

`libglfw.so.3` is shipped inside the archive (`runtimes/linux-x64/native/` and next to `OpenDevelop`)
because Silk.NET looks for it there. If GLFW still cannot be loaded, the error names the file it
tried; check with,

``` sh
ldd libglfw.so.3
```

No GPU adapter or a black window
--------------------------------

The windowing backend goes through wgpu, which needs a Vulkan driver. On a machine without a GPU -
a container, a VM, a CI runner - install the software driver:

``` sh
sudo apt-get install -y mesa-vulkan-drivers
```

For a headless machine, run under a virtual display:

``` sh
xvfb-run -a ./OpenDevelop
```

The GTK designer needs GTK 4
----------------------------

The GTK 4 designer renders its preview in an isolated child process that loads GTK 4. Without it the
designer reports that the host could not start, while the rest of the IDE keeps working:

``` sh
sudo apt-get install -y libgtk-4-1        # Debian/Ubuntu
sudo dnf install gtk4                     # Fedora
```

The classic WinForms designer is not available on Linux; its host is Windows-only.
