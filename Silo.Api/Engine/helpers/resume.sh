#!/usr/bin/env bash
# Every script shares the same header of variables, even ones it does not use.
# shellcheck disable=SC2034
#
# resume.sh - start a stopped container again, keeping its files and IP.
#
# Usage: resume.sh <id> <hostname> <memory> <cpu> <pids> <ip>
#
# Added for the web API (not in Silo-2). start.sh only creates new containers
# and refuses one whose files exist. After stop.sh the files, the cgroup and
# the network namespace are all still there, so only the launch step of
# start.sh is needed. After a reboot the cgroup and network namespace are gone
# (both live in memory), so they are created again here.
#
# Unlike start.sh, a failure never removes anything: the container's files are
# the user's data.

set -euo pipefail

if [[ $# -ne 6 ]]; then
    echo "usage: resume.sh <id> <hostname> <memory> <cpu> <pids> <ip>" >&2
    exit 2
fi

ID=$1
DATA=/var/lib/silo
IMAGE=$DATA/images/alpine
DIR=$DATA/containers/$ID
ROOTFS=$DIR/rootfs
CG=/sys/fs/cgroup/silo/$ID
HELPERS=$(dirname "$(readlink -f "$0")")

HOSTNAME_ARG=$2
MEMORY=$3
CPU=$4
PIDS=$5
IP=$6
NETNS=silo-$ID

# Same checks as start.sh.
if [[ ! $ID =~ ^[0-9a-f]{12}$ ]]; then
    echo "resume.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi
if [[ ! $CPU =~ ^[0-9]+$ ]]; then
    echo "resume.sh: invalid cpu '$CPU' (expected a number)" >&2
    exit 2
fi
if [[ ! $IP =~ ^10\.0\.0\.([1-9][0-9]{0,2})$ ]] \
    || (( BASH_REMATCH[1] < 2 || BASH_REMATCH[1] > 254 )); then
    echo "resume.sh: invalid ip '$IP' (expected 10.0.0.2 to 10.0.0.254)" >&2
    exit 2
fi

# 1. The container must exist (created by start.sh) and be stopped.
if [[ ! -d $ROOTFS ]]; then
    echo "resume.sh: container $ID has no files (was it deleted?)" >&2
    exit 1
fi
if [[ -f $CG/cgroup.procs && -n $(cat "$CG/cgroup.procs") ]]; then
    echo "resume.sh: container $ID is already running" >&2
    exit 1
fi

# 2. The cgroup (gone after a reboot), with the current limits.
mkdir -p /sys/fs/cgroup/silo
echo "+cpu +memory +pids" > /sys/fs/cgroup/silo/cgroup.subtree_control
mkdir -p "$CG"
echo "$MEMORY" > "$CG/memory.max"
if [[ -f $CG/memory.swap.max ]]; then
    echo 0 > "$CG/memory.swap.max"
fi
echo "$((CPU * 1000)) 100000" > "$CG/cpu.max"
echo "$PIDS" > "$CG/pids.max"

# 3. The network. net-setup.sh only adds what is missing (and puts silo0 back
#    in firewalld's trusted zone after a reload). The namespace survives a
#    stop, but not a reboot.
bash "$HELPERS/net-setup.sh"
if [[ ! -e /run/netns/$NETNS ]]; then
    bash "$HELPERS/net-add.sh" "$ID" "$IP"
fi
echo "$IP" > "$DIR/ip"

# 4. Launch, exactly like step 6 of start.sh (see the comments there).
setsid nsenter --net="/run/netns/$NETNS" \
    bash "$HELPERS/launch.sh" "$CG" "$ROOTFS" "$HOSTNAME_ARG" /bin/sh -c 'tail -f /dev/null' \
    < /dev/null > "$DIR/container.log" 2>&1 &
echo $! > "$DIR/pid"

# 5. Wait up to 2 seconds for a process to appear in the cgroup.
for _ in $(seq 20); do
    if [[ -n $(cat "$CG/cgroup.procs") ]]; then
        exit 0
    fi
    sleep 0.1
done

echo "resume.sh: container $ID did not start. Log:" >&2
cat "$DIR/container.log" >&2
exit 1
