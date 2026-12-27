#!/bin/bash
# Which version a release run publishes, or why it may not. Release.yml asks before it builds anything, so a mistyped version
# or another branch can't replace something that's out:
#   bash .github/scripts/release-version.sh <ref> <newest release's tag> <version asked for> < taken
# ref      refs/heads/main: any version above the newest release. Or refs/tags/<newest release>: a patch of it, which is the
#          same panel on a newer .NET, without what waits on main (dotnet-patch-watch.yml)
# newest   empty before the first release
# version  empty: the next patch that's free. A run that failed halfway can leave its tag or image behind
# taken    every version that has a git tag, a release or an image, one a line, with or without the v
# Tests: bash .github/scripts/test-release-version.sh
set -euo pipefail

ref="$1"
tag="$2"
version="$3"
taken=$(sed 's/^v//')

refuse() { echo "::error::$1" >&2; exit 1; }
is_version() { [[ "$1" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]]; }
is_taken() { grep -qxF -- "$1" <<< "$taken"; }
is_higher() { [ "$1" != "$2" ] && [ "$(printf '%s\n%s\n' "$1" "$2" | sort -V | tail -n1)" = "$1" ]; }

newest="${tag:-v0.0.0}"
newest="${newest#v}"
is_version "$newest" || refuse "The newest release's tag isn't a version: $tag"
IFS=. read -r major minor patch <<< "$newest"

if [ "$ref" != "refs/heads/main" ] && [ "$ref" != "refs/tags/$tag" ]; then
  refuse "Releases are built from main, or from the newest release's tag (${tag:-none yet}) for a patch of it, not from $ref."
fi

if [ -z "$version" ]; then
  patch=$((patch + 1))
  while is_taken "$major.$minor.$patch"; do patch=$((patch + 1)); done
  version="$major.$minor.$patch"
fi

is_version "$version" || refuse "Not a version like 1.5.0: $version"
if is_taken "$version"; then refuse "$version is taken: it has a tag, a release or an image already. If a run of it failed halfway, choose Re-run failed jobs there."; fi
is_higher "$version" "$newest" || refuse "$version isn't higher than the newest release, $newest."
if [ "$ref" != "refs/heads/main" ] && [ "${version%.*}" != "$major.$minor" ]; then
  refuse "$version isn't a patch of $newest. Run it from main."
fi
echo "$version"
