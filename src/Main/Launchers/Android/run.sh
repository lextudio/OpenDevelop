#!/bin/sh
# Installs what build.sh made on a device or an emulator and starts it. The first start of each build unpacks the IDE's files.
#
#   ./run.sh [name=value ...]        name=value: environment of the IDE, at most 91 characters together
#   ANDROID_SERIAL=emulator-5580     which device, when there are several
set -eu
cd "$(dirname "$0")/../../../../artifacts/android"
adb=${ANDROID_HOME:-$HOME/Library/Android/sdk}/platform-tools/adb
package=com.lextudio.opendevelop

for argument; do
	case $argument in
		*=*) ;;
		*) echo "Unknown argument $argument" >&2; exit 1 ;;
	esac
done

"$adb" wait-for-device
"$adb" install -r OpenDevelop.apk
"$adb" shell am force-stop $package
"$adb" shell setprop debug.opendevelop.env "'$*'"
"$adb" shell am start -n $package/.LibreWpfActivity
