#!/usr/bin/env bash
# Checks that nuget.org lists the OpenAvalon version that the template "WPF Application (OpenAvalon)" gives a new project.
#   template-version-published.sh [project file] [address of the package index]
# Downloads only the list of versions. Exit 0 when the version is listed, 1 when it is not, 2 when that cannot be found out.
set -euo pipefail
project=${1:-src/Main/SharpDevelop/SharpDevelop.csproj}
index=${2:-https://api.nuget.org/v3-flatcontainer/openavalon.sdk/index.json}
version=$(sed -n 's:.*<OpenAvalonTemplateVersion>\(.*\)</OpenAvalonTemplateVersion>.*:\1:p' "$project")
[[ -n "$version" ]] || { echo "::error::$project has no OpenAvalonTemplateVersion."; exit 2; }
versions=$(curl --fail --silent --show-error --location --retry 5 --retry-all-errors --max-time 60 "$index") \
  || { echo "::error::The versions of OpenAvalon.Sdk could not be read from $index."; exit 2; }
if ! grep -qF "\"$version\"" <<< "$versions"; then
  echo "::error::nuget.org has no OpenAvalon.Sdk $version, so projects from the WPF template would not restore. Publish it there, or set OpenAvalonTemplateVersion in $project to a published version."
  exit 1
fi
echo "OpenAvalon.Sdk $version is on nuget.org."
