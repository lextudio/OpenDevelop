#!/usr/bin/env bash
#
# Pushes one package to the organization's GitHub Packages in the place of the same version, if that is there already.
#   GH_TOKEN=... bash .github/ci/replace-package.sh <folder>/<id>.<version>.nupkg <id> <version>
#
# GitHub Packages never changes a version, and a tag can move to a newer commit until its release is public. So the version of the
# earlier run is deleted first. The last version of a package cannot be deleted alone; then the package goes, and the push makes it again.
# The token needs packages: write, and this repository the admin role for the package, which it has as the one that made it.
set -euo pipefail

package="$1" id="$2" version="$3"
[[ -f "$package" ]] || { echo "::error::$package does not exist."; exit 1; }
path="orgs/lextudio/packages/nuget/$id"

errors="$(mktemp)"
if versions="$(gh api --paginate "$path/versions?per_page=100" --jq '.[] | "\(.id) \(.name)"' 2>"$errors")"; then
  old="$(awk -v version="$version" 'tolower($2) == tolower(version) { print $1 }' <<< "$versions")"
  if [[ -n "$old" ]]; then
    if [[ "$(grep -c . <<< "$versions")" == 1 ]]; then target="$path"; else target="$path/versions/$old"; fi
    gh api --method DELETE "$target"
    echo "$id $version of an earlier run is deleted. If the push below fails, run this job again."
  fi
elif ! grep -q 'HTTP 404' "$errors"; then
  # 404: the package is new.
  cat "$errors" >&2
  exit 1
fi

# No --skip-duplicate: the version that is still there would be the old one.
dotnet nuget push "$package" --source https://nuget.pkg.github.com/lextudio/index.json --api-key "$GH_TOKEN"
