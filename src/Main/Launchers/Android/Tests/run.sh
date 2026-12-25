#!/bin/sh
# Tests without a device what stands for `dotnet` on the tablet: Native/dotnet.c, compiled for this computer, and ../Shared/Ide/BuildHost.cs with the
# packed SDK. Run build.sh first.
set -eu
cd "$(dirname "$0")"
files=$(cd ../../../../../artifacts/android/files && pwd)
dotnet=${DOTNET:-dotnet}
work=$(mktemp -d)
server=
trap 'if [ -n "$server" ]; then kill "$server" 2>/dev/null || true; fi; rm -rf "$work"' EXIT

failures=0
check() { # <name> <expected> <actual>
	if [ "$2" = "$3" ]; then
		echo "passed: $1"
	else
		echo "FAILED: $1: expected '$2', got '$3'; the program wrote:"
		head -20 "$work/out" | cut -c1-400
		failures=$((failures + 1))
	fi
}
# Runs the program; its exit code is in $code, its output in $work/out.
program() {
	code=0
	"$work/dotnet" "$@" >"$work/out" 2>&1 || code=$?
}

cc -Wall -Wextra -Werror -o "$work/dotnet" ../Native/dotnet.c
"$dotnet" build ServeBuilds.cs -v:q -o "$work/server" >"$work/server.txt"
export OD_BUILD_SOCKET="${files%/*}/t/build" DOTNET_ROOT="$files/dotnet" NUGET_PACKAGES="$work/packages" NUGET_FALLBACK_PACKAGES="$files/dotnet/packages" HOME="$work"
# .NET itself is this computer's, only the SDK is the packed one.
env -u DOTNET_ROOT "$dotnet" "$work/server/ServeBuilds.dll" "$files" >"$work/server.txt" 2>&1 &
server=$!

mkdir "$work/lib"
cd "$work/lib"
echo '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>' >Lib.csproj
echo 'public class Greeter { public string Name => "tablet"; }' >Greeter.cs

program --version
check "the version is the packed SDK's" "$(ls "$files/dotnet/sdk")" "$(cat "$work/out")"

program build Lib.csproj
check "a library is built" 0 "$code"
check "its assembly is there" bin/Debug/net11.0/Lib.dll "$(ls bin/Debug/net11.0/Lib.dll 2>&1)"

echo 'public class Greeter { public string Name => tablet; }' >Greeter.cs
program build Lib.csproj
check "a mistake fails the build" 1 "$code"
check "and is reported once with its place" 1 "$(grep -c 'Greeter.cs(1,46): error CS0103' "$work/out")"

echo 'public class Greeter { public string Name => "again"; }' >Greeter.cs
"$work/dotnet" msbuild Lib.csproj -t:Rebuild >/dev/null 2>&1 &
stopped=$!
sleep 1
kill "$stopped" 2>/dev/null || true
wait "$stopped" 2>/dev/null || true
program build Lib.csproj
check "a build after a cancelled one succeeds" 0 "$code"

mkdir "$work/wpf"
cd "$work/wpf"
version=$(ls "$files/dotnet/packages/openavalon.sdk")
echo "<Project Sdk=\"OpenAvalon.Sdk/$version\"><PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net11.0-windows</TargetFramework><UseWPF>true</UseWPF></PropertyGroup></Project>" >Wpf.csproj
echo '<configuration><packageSources><clear /></packageSources></configuration>' >nuget.config
echo '<Application x:Class="Wpf.App" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" StartupUri="Main.xaml" />' >App.xaml
echo '<Window x:Class="Wpf.Main" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Button x:Name="Ok" /></Window>' >Main.xaml
echo 'namespace Wpf { partial class App { } public partial class Main : System.Windows.Window { public Main() { InitializeComponent(); Ok.Content = "OK"; } } }' >Main.xaml.cs
program build Wpf.csproj
check "a WPF project is built from the packed packages alone" 0 "$code"

program run Lib.csproj
check "another verb is refused" 1 "$code"

if [ "$failures" != 0 ]; then
	echo "The build process:"; cat "$work/server.txt"
	exit 1
fi
