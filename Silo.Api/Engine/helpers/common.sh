#!/usr/bin/env bash
#
# common.sh - functions shared by start.sh and resume.sh (sourced, not run).
#
# Failure reasons: when a helper knows *why* it failed, it prints a line
#   silo-error: <code>
# on stderr. The API reads the first such line and turns the code into a
# plain message for the user ("the container ran out of memory..."); the rest
# of stderr is shown as the raw details. The first line wins because the
# innermost script (e.g. net-add.sh called by start.sh) knows the most.
#
# Codes: already_exists, image_missing, files_missing, disk_full, image_copy,
# cgroup_unavailable, invalid_limit, network_setup, network, network_conflict,
# out_of_memory, pids_limit, launch_failed (and stop_timeout, delete_busy,
# not_started in other scripts).

silo_error() {
    echo "silo-error: $1" >&2
}

# A counter of a cgroup "events" file, 0 if the file or the key is missing.
# Usage: cgroup_event <cgroup> <file> <key>, e.g. cgroup_event "$CG" memory.events oom_kill
cgroup_event() {
    local n
    n=$(awk -v k="$3" '$1 == k { print $2 }' "$1/$2" 2>/dev/null || true)
    echo "${n:-0}"
}

# Checks that the host has cgroups v2 with the controllers Silo needs.
# Prints a reason and returns 1 if not.
check_cgroups() {
    local controllers c
    if [[ ! -f /sys/fs/cgroup/cgroup.controllers ]]; then
        echo "$1: /sys/fs/cgroup is not cgroups v2 (Silo needs the unified hierarchy)" >&2
        return 1
    fi
    controllers=$(cat /sys/fs/cgroup/cgroup.controllers)
    for c in cpu memory pids; do
        if [[ " $controllers " != *" $c "* ]]; then
            echo "$1: the cgroup controller '$c' is not available on this host" >&2
            return 1
        fi
    done
}

# Waits until the container command runs, then returns 0. Otherwise explains
# why on stderr (ending with a silo-error line) and returns 1.
#
# Usage: wait_started <script> <id> <cgroup> <launcher-pid> <log> <oom-before> <pids-before>
#
# "Running" means a process named "tail" (the container command) is in the
# cgroup: launch.sh joining the cgroup is not enough, because the kernel can
# still kill it a moment later (out of memory while init.sh sets up the
# mounts). <oom-before> and <pids-before> are the cgroup's oom_kill and
# pids "max" counters before the launch (resume.sh reuses a cgroup).
wait_started() {
    local script=$1 id=$2 cg=$3 pid=$4 log=$5 oom_before=$6 pids_before=$7
    local procs="" p status=0
    for _ in $(seq 50); do  # up to 5 seconds
        procs=$(cat "$cg/cgroup.procs" 2>/dev/null || true)
        for p in $procs; do
            if [[ $(cat "/proc/$p/comm" 2>/dev/null) == tail ]]; then
                return 0
            fi
        done
        # The launcher is gone and nothing is left: it won't get better.
        if [[ -z $procs ]] && ! kill -0 "$pid" 2>/dev/null; then
            break
        fi
        sleep 0.1
    done

    # Still alive after 5 seconds but no "tail" seen (very slow host):
    # treat it as started, like before, unless the kernel killed something.
    if [[ -n $procs ]] \
        && (( $(cgroup_event "$cg" memory.events oom_kill) == oom_before )); then
        return 0
    fi

    # Exit status of the launcher, if it has ended (137 = killed by SIGKILL).
    if ! kill -0 "$pid" 2>/dev/null; then
        wait "$pid" 2>/dev/null || status=$?
    fi

    echo "$script: container $id did not start (launcher exit status $status). Log:" >&2
    cat "$log" >&2 || true
    if (( $(cgroup_event "$cg" memory.events oom_kill) > oom_before )); then
        echo "$script: the kernel killed it: out of memory (memory.max = $(cat "$cg/memory.max" 2>/dev/null))" >&2
        silo_error out_of_memory
    elif (( $(cgroup_event "$cg" pids.events max) > pids_before )); then
        echo "$script: a fork failed: process limit reached (pids.max = $(cat "$cg/pids.max" 2>/dev/null))" >&2
        silo_error pids_limit
    else
        silo_error launch_failed
    fi
    return 1
}
