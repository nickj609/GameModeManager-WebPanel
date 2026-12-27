#!/bin/bash
# Tests release-version.sh: which versions a release run takes and which it refuses. Run by checks.yml, or here:
#   bash .github/scripts/test-release-version.sh
set -uo pipefail
cd "$(dirname "$0")"

main=refs/heads/main
out=$'v1.0.0\nv1.4.0\nv1.4.1\n1\nlatest\n1.4.0\n1.4.1'   # Git tags and releases have the v, images don't
failed=0

# expect <the version, or "refused"> <ref> <newest release> <version asked for> [taken]
expect() {
  local got
  got=$(bash release-version.sh "$2" "$3" "$4" <<< "${5-$out}" 2> /dev/null) || got=refused
  if [ "$got" != "$1" ]; then
    echo "ref $2, newest \"$3\", asked for \"$4\": $got, not $1"
    failed=1
  fi
}

# From main: anything above the newest release
expect 1.4.2 $main v1.4.1 1.4.2
expect 1.5.0 $main v1.4.1 1.5.0
expect 2.0.0 $main v1.4.1 2.0.0
expect 1.10.0 $main v1.9.0 1.10.0
expect refused $main v1.10.0 1.9.0
expect refused $main v1.4.1 1.4.1
expect refused $main v1.4.1 1.4.0
expect refused $main v1.4.1 1.3.9   # Free, but lower

# Out already, or half out: only a tag, only an image
expect refused $main v1.4.1 1.5.0 $'v1.4.1\nv1.5.0'
expect refused $main v1.4.1 1.5.0 $'v1.4.1\n1.5.0'
expect 1.5.0 $main v1.4.1 1.5.0 $'v1.4.1\n1.5.01\n11.5.0\n1x5.0'

# Not MAJOR.MINOR.PATCH
for version in v1.5.0 1.5 1 1.5.0.0 1.5.0-beta 1.05.0 1.5.0+1 "1.5.0 " " 1.5.0" 1.5.x latest -1.5.0 $'1.5.0\n1.6.0' '$(id)'; do
  expect refused $main v1.4.1 "$version"
done

# Empty: the next free patch
expect 1.4.2 $main v1.4.1 ""
expect 1.9.10 $main v1.9.9 ""
expect 1.4.4 $main v1.4.1 "" $'v1.4.1\nv1.4.2\n1.4.3'

# From the newest release's own tag: its patches only
expect 1.4.2 refs/tags/v1.4.1 v1.4.1 ""
expect 1.4.2 refs/tags/v1.4.1 v1.4.1 1.4.2
expect refused refs/tags/v1.4.1 v1.4.1 1.5.0
expect refused refs/tags/v1.4.1 v1.4.1 2.4.2
expect refused refs/tags/v1.4.1 v1.4.1 1.4.1

# Other branches and older releases
expect refused refs/tags/v1.4.0 v1.4.1 ""
expect refused refs/heads/v1.4.1 v1.4.1 ""
expect refused refs/heads/feature/x v1.4.1 1.5.0
expect refused refs/heads/main2 v1.4.1 1.5.0
expect refused refs/tags/main v1.4.1 1.5.0
expect refused "" v1.4.1 1.5.0

# Before the first release
expect 0.0.1 $main "" "" ""
expect 1.0.0 $main "" 1.0.0 ""
expect refused refs/heads/feature/x "" 1.0.0 ""
expect refused refs/tags/v1.5.0-beta v1.5.0-beta ""   # A newest release that isn't a version

if [ $failed = 0 ]; then echo "All good."; fi
exit $failed
