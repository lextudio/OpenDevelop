#!/bin/sh
# Installs what build.sh made on an emulator that allows `adb root` and starts it. A device needs another way to put the files into the
# application's folder.
#
# The files take about 1 GB twice while they are unpacked.
#
#   ./run.sh [--files] [name=value ...]     --files: also when the device has files already; name=value: environment of the IDE
#   ANDROID_SERIAL=emulator-5580            which device, when there are several
set -eu
cd "$(dirname "$0")/../../../../artifacts/android"
adb=${ANDROID_HOME:-$HOME/Library/Android/sdk}/platform-tools/adb
package=com.lextudio.opendevelop
target=/data/data/$package/files

push=false settings=
for argument; do
	case $argument in
		--files) push=true ;;
		*=*) settings="$settings$argument
" ;;
		*) echo "Unknown argument $argument" >&2; exit 1 ;;
	esac
done

"$adb" root >/dev/null
"$adb" wait-for-device
"$adb" install -r OpenDevelop.apk
"$adb" shell am force-stop $package
"$adb" shell test -d $target/ide || push=true
if $push; then
	# One archive: thousands of small files take far longer.
	COPYFILE_DISABLE=1 tar -C files -cf files.tar .
	"$adb" push files.tar /data/local/tmp/opendevelop.tar
	rm files.tar
	"$adb" shell "mkdir -p $target && rm -rf $target/ide $target/dotnet && tar -C $target -xf /data/local/tmp/opendevelop.tar; rm /data/local/tmp/opendevelop.tar"
fi
printf '%s' "$settings" | "$adb" shell "cat > $target/env"
"$adb" shell "chown -R \$(stat -c %u:%g /data/data/$package) $target && restorecon -R $target"
"$adb" shell am start -n $package/.LibreWpfActivity
