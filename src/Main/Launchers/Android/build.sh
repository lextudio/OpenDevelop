#!/bin/sh
# Builds the Android launcher with the IDE's files, from the last desktop build (./build.ps1), into artifacts/android:
#   OpenDevelop.apk  the package, with everything in it
#   files/           the IDE's files: ide/, dotnet/, git/, program/, licenses/ and OpenDevelop.Android.Ide.dll
#   packed/          the same as an archive, and its name and unpacked size
# Needs the Android workload of the .NET SDK, the Android SDK with an NDK (ANDROID_HOME), a JDK (JAVA_HOME) and PowerShell 7 (pwsh).
#
#   ./build.sh [--no-sdk]     --no-sdk: without the packed .NET SDK; the IDE then cannot build or show the WPF designer
#   IDE_SOURCE=<folder>       another checkout whose desktop build is used
set -eu
cd "$(dirname "$0")"
launchers=$(cd .. && pwd)
repository=$(cd ../../../.. && pwd)
ide_source=${IDE_SOURCE:-$repository}
output=$repository/artifacts/android
files=$output/files
dotnet=${DOTNET:-dotnet}
export NUGET_PACKAGES="${NUGET_PACKAGES:-$repository/artifacts/nuget-packages}"

with_sdk=true
for argument; do
	case $argument in
		--no-sdk) with_sdk=false ;;
		*) echo "Unknown argument $argument" >&2; exit 1 ;;
	esac
done

android_sdk=${ANDROID_HOME:-$HOME/Library/Android/sdk}
clang=$(find "$android_sdk/ndk" -path '*/bin/aarch64-linux-android30-clang' 2>/dev/null | sort | tail -1)
[ -n "$clang" ] || { echo "No NDK with an Android 30 compiler in $android_sdk; set ANDROID_HOME." >&2; exit 1; }

build() {
	"$dotnet" build "$@" -c Release -v:q -nologo "-clp:ErrorsOnly;NoSummary"
}

echo "The program that stands for dotnet"
mkdir -p obj/native/arm64-v8a
# 16384: devices with pages of 16 KB refuse anything smaller.
"$clang" -O2 -s -Wall -Wextra -fPIE -pie -Wl,-z,max-page-size=16384 -o obj/native/arm64-v8a/libdotnet.so Native/dotnet.c

echo "The IDE's files"
# Chat and the Start Page are extensions with a process of their own, which the tablet cannot start. Chat, the managers of SDKs and devices,
# Blueprint and C# Interactive run other programs, and the forms designer has a host that does not run here.
misc=AddIns/Misc/Chat,AddIns/Misc/StartPage,AddIns/Misc/AndroidSdkManager,AddIns/Misc/DeviceManager
bindings=AddIns/BackendBindings/BlueprintBinding,AddIns/BackendBindings/CSharpBinding/Interactive
others=AddIns/DisplayBindings/FormsDesigner
pwsh -NoProfile -NonInteractive "$launchers/Shared/stage-ide.ps1" "$ide_source" "$files/ide" -Without "$misc,$bindings,$others"
built=$ide_source/src/Main/SharpDevelop/bin/Debug/net11.0-windows
# The C# host, which runs in the IDE's process here, and the one library of it that the IDE does not have.
mkdir -p "$files/ide/RoslynHost"
cp "$built/RoslynHost/ICSharpCode.Roslyn.Host.dll" "$files/ide/RoslynHost/"
cp "$built/RoslynHost/ICSharpCode.Designer.Server.dll" "$files/ide/"
# The XAML language server, which runs there too, with the IDE's Roslyn. Projects for Microsoft's WPF cannot be built on the tablet.
xaml=AddIns/LanguageServices/LibreWpfXamlLanguageServer
mkdir -p "$files/ide/$xaml"
for library in LanguageServer Workspace Xaml; do cp "$ide_source/$xaml/WinUiXaml.$library.dll" "$files/ide/$xaml/"; done
build Ide/OpenDevelop.Android.Ide.csproj "-p:IdeFolder=$files/ide/"
cp Ide/bin/Release/net11.0/OpenDevelop.Android.Ide.dll "$files/"
# git's scripts; the launcher adds links to its programs.
rm -rf "$files/git"
cp -R Ide/bin/Release/net11.0/git "$files/git"
# The console of the programs that the user runs: the one of the web version, as Android's own has no colors, positions and keys.
build "$launchers/Browser/Runtime/Console/System.Console.csproj"
mkdir -p "$files/program"
cp "$launchers/Browser/Runtime/bin/System.Console.dll" "$files/program/"
# What Windows Forms asks of an operating system, also the web version's.
build "$launchers/Browser/WindowsForms/WindowsForms.csproj"
cp "$launchers/Browser/WindowsForms/bin/Release/net11.0-windows/OpenDevelop.Launchers.Browser.WindowsForms.dll" "$files/program/"

if $with_sdk; then
	echo "The packed .NET SDK"
	build "$launchers/Shared/InProcessCsc/InProcessCsc.csproj"
	"$dotnet" restore "$launchers/Shared/Sdk/WpfPackages.csproj" -v:q -nologo
	version=$("$dotnet" --version)
	sdks=$("$dotnet" --list-sdks | sed -n "s/^$version \[\(.*\)\]\$/\1/p")
	openavalon=$(sed -n 's/.*"OpenAvalon.Sdk": "\([^"]*\)".*/\1/p' "$repository/global.json")
	pwsh -NoProfile -NonInteractive "$launchers/Shared/Sdk/pack-sdk.ps1" "$files/dotnet" "$(dirname "$sdks")" "$version" "$launchers/Shared/InProcessCsc/bin/Release/net11.0/InProcessCsc.dll" "$launchers/Shared/Sdk/obj/project.assets.json" "$openavalon" -Web

	echo "The WPF design host"
	design=$ide_source/AddIns/DisplayBindings/WpfDesign/Host
	build DesignHost/OpenDevelop.Android.DesignHost.csproj "-p:HostFolder=$design/"
	pwsh -NoProfile -NonInteractive stage-design-host.ps1 "$design" "$files/ide/AddIns/DisplayBindings/WpfDesign/Host"
	cp DesignHost/bin/Release/net11.0/OpenDevelop.Android.DesignHost.dll "$files/ide/AddIns/DisplayBindings/WpfDesign/Host/"
else
	rm -rf "$files/dotnet"
fi
pwsh -NoProfile -NonInteractive hide-unsupported.ps1 "$files/ide" $($with_sdk && echo "$files/dotnet")

echo "The licenses"
# Those of the SDK are in its folder, and those of the fonts beside them in the IDE's folder.
rm -rf "$files/licenses"
cp -R "$repository/legal" "$files/licenses"
cp "$repository/LICENSE" "$repository/THIRD-PARTY-NOTICES.md" "$files/licenses/"
# Those of the libraries, .NET's runtime included.
"$dotnet" restore OpenDevelop.Android.csproj -v:q -nologo
runtime_packs=$("$dotnet" msbuild OpenDevelop.Android.csproj -t:ResolveFrameworkReferences -getItem:ResolvedRuntimePack -p:Configuration=Release \
	-p:TargetFramework=net11.0-android "-p:AndroidSdkDirectory=$android_sdk" ${JAVA_HOME:+"-p:JavaSdkDirectory=$JAVA_HOME"} |
	pwsh -NoProfile -NonInteractive -Command '($input | Out-String | ConvertFrom-Json).Items.ResolvedRuntimePack.PackageDirectory -join ","')
graphs=obj/project.assets.json,Ide/obj/project.assets.json
if $with_sdk; then graphs=$graphs,DesignHost/obj/project.assets.json,$launchers/Shared/Sdk/obj/project.assets.json; fi
DOTNET=$dotnet pwsh -NoProfile -NonInteractive "$launchers/Shared/pack-licenses.ps1" "$files" "$graphs" "$runtime_packs" -IdeSource "$ide_source"

echo "The archive"
packed=$output/packed
mkdir -p "$packed"
COPYFILE_DISABLE=1 tar -C "$files" -cf - . | gzip >"$packed/files.tgz"
# Its checksum and size, by which the launcher tells it from that of another version; and the size of the files on a disk.
{ cksum <"$packed/files.tgz"; echo $(($(du -sk "$files" | cut -f1) * 1024)); } >"$packed/files.txt"

echo "The package"
pwsh -NoProfile -NonInteractive make-start-logo.ps1 "$launchers/Browser/Page/wwwroot/index.html" obj/start-logo
build OpenDevelop.Android.csproj -f net11.0-android "-p:AndroidSdkDirectory=$android_sdk" ${JAVA_HOME:+"-p:JavaSdkDirectory=$JAVA_HOME"}
cp bin/Release/net11.0-android/android-arm64/com.lextudio.opendevelop-Signed.apk "$output/OpenDevelop.apk"
du -sh "$output/OpenDevelop.apk" "$files"/*
