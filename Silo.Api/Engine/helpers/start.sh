#!/usr/bin/env bash
#
# start.sh - create and start one container in the background.
#
# Usage: start.sh <id> <hostname> <memory> <cpu> <pids> <ip>
#
# Copies the Alpine image, creates the container's cgroup with its limits and
# its network, then starts launch.sh detached from the terminal. Returns once
# the container is running; the container keeps running after this script exits.

set -euo pipefail

if [[ $# -ne 6 ]]; then
    echo "usage: start.sh <id> <hostname> <memory> <cpu> <pids> <ip>" >&2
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

# Not "HOSTNAME": bash already sets that variable to the host's name.
HOSTNAME_ARG=$2
MEMORY=$3
CPU=$4
PIDS=$5
IP=$6
NETNS=silo-$ID

# The ID becomes part of paths (and delete.sh runs rm -rf on one), so it must
# be exactly 12 lowercase hex characters: never something like "../../etc".
if [[ ! $ID =~ ^[0-9a-f]{12}$ ]]; then
    echo "start.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi

# CPU goes into $(( )) below. Bash arithmetic evaluates text as an expression
# (which can even run commands), so only plain digits are accepted.
if [[ ! $CPU =~ ^[0-9]+$ ]]; then
    echo "start.sh: invalid cpu '$CPU' (expected a number)" >&2
    exit 2
fi

# Same IP rule as net-add.sh: 10.0.0.2 to 10.0.0.254, no leading zeros.
# Checked here too so a bad IP fails before anything is created.
if [[ ! $IP =~ ^10\.0\.0\.([1-9][0-9]{0,2})$ ]] \
    || (( BASH_REMATCH[1] < 2 || BASH_REMATCH[1] > 254 )); then
    echo "start.sh: invalid ip '$IP' (expected 10.0.0.2 to 10.0.0.254)" >&2
    exit 2
fi

# 1. Refuse to reuse an existing container (or a leftover cgroup or network
#    namespace with the same ID), so the cleanup below can never remove
#    something we didn't create.
if [[ -e $DIR || -e $CG || -e /run/netns/$NETNS ]]; then
    echo "start.sh: container $ID already exists" >&2
    silo_error already_exists
    exit 1
fi

# Checks of the host, before anything is created (nothing to clean up yet).
if [[ ! -d $IMAGE ]]; then
    echo "start.sh: base image $IMAGE not found (see the README: setup-alpine.sh)" >&2
    silo_error image_missing
    exit 1
fi
if ! check_cgroups start.sh; then
    silo_error cgroup_unavailable
    exit 1
fi

# 8. (Set up first so it covers every step below.) On any failing command,
#    undo whatever was created so far.
cleanup() {
    trap - ERR  # don't run cleanup again if something in here fails
    if [[ -f $CG/cgroup.kill ]]; then
        # Kill anything already started, wait for it to exit, then remove the
        # cgroup (the kernel refuses to remove a cgroup that has processes).
        echo 1 > "$CG/cgroup.kill" || true
        for _ in $(seq 20); do
            [[ -z $(cat "$CG/cgroup.procs") ]] && break
            sleep 0.1
        done
        rmdir "$CG" || true
    fi
    # After the kill, so no process keeps the network namespace alive.
    bash "$HELPERS/net-remove.sh" "$ID" || true
    rm -rf "$DIR"
}
trap cleanup ERR

# A step failed for a known reason: say which, undo everything, stop.
# Usage: some_command || fail <code> "<message>"
fail() {
    echo "start.sh: $2" >&2
    silo_error "$1"
    cleanup
    exit 1
}

# 2. Copy the image. cp -a keeps owners, permissions and symlinks (Alpine's
#    /bin is mostly symlinks to busybox). $ROOTFS must not exist yet: if it
#    did, cp would copy the image *inside* it as $ROOTFS/alpine.
mkdir -p "$DIR"
if ! copy_out=$(cp -a "$IMAGE" "$ROOTFS" 2>&1); then
    echo "$copy_out" >&2
    if [[ $copy_out == *"No space left on device"* ]]; then
        fail disk_full "not enough disk space to copy the image"
    fi
    fail image_copy "could not copy the image to $ROOTFS"
fi

# 3. Parent cgroup for all Silo containers. In cgroups v2 a controller
#    (cpu, memory, pids) is only available in a cgroup if its parent lists it
#    in cgroup.subtree_control, so we enable them for the children of silo/.
mkdir -p /sys/fs/cgroup/silo || fail cgroup_unavailable "could not create /sys/fs/cgroup/silo"
echo "+cpu +memory +pids" > /sys/fs/cgroup/silo/cgroup.subtree_control \
    || fail cgroup_unavailable "could not enable cpu, memory and pids for /sys/fs/cgroup/silo"

# 4. The container's own cgroup and its limits. The kernel checks each value:
#    a refused write is a bad limit.
mkdir "$CG" || fail cgroup_unavailable "could not create the cgroup $CG"
echo "$MEMORY" > "$CG/memory.max" || fail invalid_limit "the kernel refused memory '$MEMORY'"
# Without this, a container over its memory limit would be pushed to swap
# instead of being killed. The file only exists if the host has swap support.
if [[ -f $CG/memory.swap.max ]]; then
    echo 0 > "$CG/memory.swap.max"
fi
# cpu.max is "<quota> <period>" in microseconds: the cgroup may run <quota>
# out of every <period>. 50% of one core = 50000 out of 100000.
echo "$((CPU * 1000)) 100000" > "$CG/cpu.max" || fail invalid_limit "the kernel refused cpu $CPU%"
echo "$PIDS" > "$CG/pids.max" || fail invalid_limit "the kernel refused pids $PIDS"

# 5. The network: the shared bridge and NAT (only created the first time),
#    then this container's own namespace, veth pair and IP.
bash "$HELPERS/net-setup.sh" || fail network_setup "could not set up the host network (bridge silo0, NAT)"
bash "$HELPERS/net-add.sh" "$ID" "$IP" || fail network "could not create the network of container $ID"

# DNS server for programs in the container. rm first: if the image had a
# symlink here (e.g. to an absolute path), writing through it would change a
# file on the host instead.
rm -f "$ROOTFS/etc/resolv.conf"
echo "nameserver 1.1.1.1" > "$ROOTFS/etc/resolv.conf"

# Saved so Silo can tell which IPs are already used.
echo "$IP" > "$DIR/ip"

# 6. Start the container in the background, inside its network namespace.
#    - setsid: new session with no controlling terminal, so the container
#      isn't tied to this terminal (closing it or Ctrl+C won't reach it).
#    - nsenter --net=/run/netns/silo-<id>: runs launch.sh inside the network
#      namespace prepared in step 5. Namespaces are inherited: unshare (in
#      launch.sh) creates new mount/PID/UTS namespaces but keeps the network
#      one, so the container is born with eth0 already configured. No "go"
#      signal is needed: nothing has to be set up after the container starts.
#      (Not "ip netns exec": it also remounts /sys for the new network, which
#      hides /sys/fs/cgroup, and launch.sh could no longer join the cgroup.
#      nsenter only switches the network namespace.)
#    - stdin from /dev/null and output to container.log: the container must
#      not keep this script's stdout/stderr pipes open, or Silo (which reads
#      them to the end) would wait forever.
#    - tail -f /dev/null does nothing forever, which keeps the container alive
#      until stop.sh kills it.
#    $! is the PID of setsid. (shell.sh no longer relies on it: it finds the
#    container through its cgroup.)
setsid nsenter --net="/run/netns/$NETNS" \
    bash "$HELPERS/launch.sh" "$CG" "$ROOTFS" "$HOSTNAME_ARG" /bin/sh -c 'tail -f /dev/null' \
    < /dev/null > "$DIR/container.log" 2>&1 &
LAUNCHER=$!
echo "$LAUNCHER" > "$DIR/pid"

# 7. Wait until the container command runs (up to 5 seconds). If it doesn't,
#    wait_started prints why (out of memory, process limit, the log) and we
#    undo everything.
if ! wait_started start.sh "$ID" "$CG" "$LAUNCHER" "$DIR/container.log" 0 0; then
    cleanup
    exit 1
fi
