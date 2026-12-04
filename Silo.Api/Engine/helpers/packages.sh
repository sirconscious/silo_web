#!/usr/bin/env bash
# Every script shares the same header of variables, even ones it does not use.
# shellcheck disable=SC2034
#
# packages.sh - list, search, install or remove Alpine packages (apk) inside
# a running container. The image is Alpine: BusyBox gives the basic commands,
# and apk installs anything else (bash, curl, htop, vim...).
#
# Usage: packages.sh <id> list
#        packages.sh <id> search <term>
#        packages.sh <id> add <name>...
#        packages.sh <id> del <name>...
#
# apk's own output goes to stdout (errors included), so the caller can show
# it as is. The exit code is apk's.

set -euo pipefail

if [[ $# -lt 2 ]]; then
    echo "usage: packages.sh <id> list|search|add|del [names...]" >&2
    exit 2
fi

ID=$1
ACTION=$2
shift 2
DATA=/var/lib/silo
IMAGE=$DATA/images/alpine
DIR=$DATA/containers/$ID
ROOTFS=$DIR/rootfs
CG=/sys/fs/cgroup/silo/$ID
HELPERS=$(dirname "$(readlink -f "$0")")

# The ID becomes part of paths, so it must be exactly 12 lowercase hex characters.
if [[ ! $ID =~ ^[0-9a-f]{12}$ ]]; then
    echo "packages.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi

# Package names (and the search term) are passed to apk as arguments, never
# through a shell, but they are still checked: lowercase letters, digits and
# . _ + - only, not starting with "-" (so apk can't read one as an option).
for name in "$@"; do
    if [[ ! $name =~ ^[a-z0-9][a-z0-9._+-]{0,99}$ ]]; then
        echo "packages.sh: invalid package name '$name'" >&2
        exit 2
    fi
done

# 1. Find the container's PID 1 (same as shell.sh: the process of the cgroup
#    whose last NSpid is 1).
child=""
if [[ -f $CG/cgroup.procs ]]; then
    while read -r pid; do
        if [[ $(awk '/^NSpid:/ { print $NF }' "/proc/$pid/status" 2>/dev/null) == 1 ]]; then
            child=$pid
            break
        fi
    done < "$CG/cgroup.procs"
fi
if [[ -z $child ]]; then
    echo "packages.sh: container $ID is not running" >&2
    exit 1
fi

# 2. Join the container's cgroup, so apk counts against its limits like
#    anything else running inside.
echo $$ > "$CG/cgroup.procs"

# Runs a command inside the container (its files, network, processes), with
# a clean environment instead of the API's.
run() {
    nsenter --target "$child" --mount --uts --pid --net --root --wd \
        /usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/root "$@"
}

# apk needs the package index to search or install. A fresh container has
# none, so it is downloaded the first time (apk update), then reused.
ensure_index() {
    if ! run sh -c 'ls /var/cache/apk/APKINDEX.*.tar.gz >/dev/null 2>&1'; then
        run apk update --quiet
    fi
}

case $ACTION in
    list)
        # Every installed package, then the ones the user asked for (the
        # "world"); the others are dependencies.
        run apk list --installed 2>&1
        echo "--- world"
        run cat /etc/apk/world
        ;;
    search)
        [[ $# -eq 1 ]] || { echo "packages.sh: search takes one term" >&2; exit 2; }
        ensure_index
        run apk search --verbose --description "$1" 2>&1
        ;;
    add)
        [[ $# -ge 1 ]] || { echo "packages.sh: add needs package names" >&2; exit 2; }
        ensure_index
        run apk add --no-progress -- "$@" 2>&1
        ;;
    del)
        [[ $# -ge 1 ]] || { echo "packages.sh: del needs package names" >&2; exit 2; }
        run apk del --no-progress -- "$@" 2>&1
        ;;
    *)
        echo "packages.sh: unknown action '$ACTION' (list, search, add or del)" >&2
        exit 2
        ;;
esac
