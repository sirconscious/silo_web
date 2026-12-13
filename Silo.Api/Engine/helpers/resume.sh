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
# silo_error, check_cgroups, wait_started (failure reasons for the API).
source "$HELPERS/common.sh"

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
    silo_error files_missing
    exit 1
fi
if [[ -f $CG/cgroup.procs && -n $(cat "$CG/cgroup.procs") ]]; then
    echo "resume.sh: container $ID is already running" >&2
    exit 1
fi

# A step failed for a known reason: say which and stop. Nothing is removed
# (see above).
# Usage: some_command || fail <code> "<message>"
fail() {
    echo "resume.sh: $2" >&2
    silo_error "$1"
    exit 1
}

# 2. The cgroup (gone after a reboot), with the current limits. A cgroup left
#    by stop.sh is empty: remove it and make a new one, so its counters
#    (oom_kill...) only count this run. If the kernel still holds it, keep it.
check_cgroups resume.sh || fail cgroup_unavailable "cgroups v2 with cpu, memory and pids is needed"
if [[ -d $CG && -z $(cat "$CG/cgroup.procs") ]]; then
    rmdir "$CG" 2>/dev/null || true
fi
mkdir -p /sys/fs/cgroup/silo || fail cgroup_unavailable "could not create /sys/fs/cgroup/silo"
echo "+cpu +memory +pids" > /sys/fs/cgroup/silo/cgroup.subtree_control \
    || fail cgroup_unavailable "could not enable cpu, memory and pids for /sys/fs/cgroup/silo"
mkdir -p "$CG" || fail cgroup_unavailable "could not create the cgroup $CG"
echo "$MEMORY" > "$CG/memory.max" || fail invalid_limit "the kernel refused memory '$MEMORY'"
if [[ -f $CG/memory.swap.max ]]; then
    echo 0 > "$CG/memory.swap.max"
fi
echo "$((CPU * 1000)) 100000" > "$CG/cpu.max" || fail invalid_limit "the kernel refused cpu $CPU%"
echo "$PIDS" > "$CG/pids.max" || fail invalid_limit "the kernel refused pids $PIDS"

# 3. The network. net-setup.sh only adds what is missing (and puts silo0 back
#    in firewalld's trusted zone after a reload). The namespace survives a
#    stop, but not a reboot.
bash "$HELPERS/net-setup.sh" || fail network_setup "could not set up the host network (bridge silo0, NAT)"
if [[ ! -e /run/netns/$NETNS ]]; then
    bash "$HELPERS/net-add.sh" "$ID" "$IP" || fail network "could not create the network of container $ID"
fi
echo "$IP" > "$DIR/ip"

# Counters before the launch: the cgroup may be the one kept from before.
OOM_BEFORE=$(cgroup_event "$CG" memory.events oom_kill)
PIDS_BEFORE=$(cgroup_event "$CG" pids.events max)

# 4. Launch, exactly like step 6 of start.sh (see the comments there).
setsid nsenter --net="/run/netns/$NETNS" \
    bash "$HELPERS/launch.sh" "$CG" "$ROOTFS" "$HOSTNAME_ARG" /bin/sh -c 'tail -f /dev/null' \
    < /dev/null > "$DIR/container.log" 2>&1 &
LAUNCHER=$!
echo "$LAUNCHER" > "$DIR/pid"

# 5. Wait until the container command runs (see start.sh). The files stay.
wait_started resume.sh "$ID" "$CG" "$LAUNCHER" "$DIR/container.log" "$OOM_BEFORE" "$PIDS_BEFORE"
