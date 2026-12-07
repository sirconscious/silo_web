#!/usr/bin/env bash
#
# net-isolate.sh - keep the containers of different groups apart.
#
# Usage: net-isolate.sh add <id> <group>    (after the container's network exists)
#        net-isolate.sh remove <id>
#
# Every container's veth is plugged into the same bridge, silo0, so by
# default any container can reach any other. A group is a tenant, so its
# containers must only reach each other (and the host / the internet).
#
# How: nftables rules in the "bridge" family, which see frames switched
# between two ports of a bridge (no br_netfilter module needed):
#
#   map port_group:  veth -> group number   (the port's group, as a packet mark)
#   set member:      veth . group number    (which group each port belongs to)
#
#   forward chain, for frames switched by silo0:
#     mark = group of the port it came in on
#     accept if (port it goes out on . mark) is in member, i.e. same group
#     drop everything else
#
# A port that isn't in the map (a container started before its rule exists)
# matches nothing and is dropped: fail closed.
#
# A container could also send a packet to the gateway (10.0.0.1) asking the
# host to route it back to another container. That is routed, not switched,
# so a second rule in the "inet" family drops anything routed from silo0
# back into silo0. Containers never need that: they are on the same /24.
#
# The rules live in their own tables (silo_isolation), so firewalld or
# Docker reloading their own rules doesn't remove them. They don't survive a
# reboot (neither do the containers); the API puts them back at startup.

set -euo pipefail

TABLE=silo_isolation
BRIDGE=silo0

usage() {
    echo "usage: net-isolate.sh add <id> <group> | net-isolate.sh remove <id>" >&2
    exit 2
}

[[ $# -ge 2 ]] || usage
ACTION=$1
ID=$2

# Same rule as the other scripts: 12 lowercase hex characters.
if [[ ! $ID =~ ^[0-9a-f]{12}$ ]]; then
    echo "net-isolate.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi
VETH=veth${ID:0:8}

if ! command -v nft >/dev/null; then
    echo "net-isolate.sh: nft not found (on Fedora: sudo dnf install nftables)" >&2
    exit 1
fi

# Creates the tables and chains once. Their content never changes; only the
# map and the set get elements.
ensure_tables() {
    if ! nft list table bridge "$TABLE" &>/dev/null; then
        nft -f - <<EOF
table bridge $TABLE {
    map port_group { type ifname : mark; }
    set member { type ifname . mark; }
    chain forward {
        type filter hook forward priority 0; policy accept;
        # Only silo0: other bridges on the host (docker0, virbr0...) are not ours.
        meta ibrname != "$BRIDGE" accept
        meta mark set iifname map @port_group
        oifname . meta mark @member accept
        drop
    }
}
EOF
    fi
    if ! nft list table inet "$TABLE" &>/dev/null; then
        nft -f - <<EOF
table inet $TABLE {
    chain forward {
        type filter hook forward priority 0; policy accept;
        iifname "$BRIDGE" oifname "$BRIDGE" drop
    }
}
EOF
    fi
}

# Removes the port from the map and the set. The set entry needs the group,
# which is read back from the map.
remove_port() {
    local out mark
    out=$(nft get element bridge "$TABLE" port_group "{ \"$VETH\" }" 2>/dev/null) || return 0
    mark=$(grep -oE ': 0x[0-9a-f]+' <<<"$out" | head -n1 | cut -c3-)
    nft delete element bridge "$TABLE" port_group "{ \"$VETH\" }"
    if [[ -n $mark ]]; then
        nft delete element bridge "$TABLE" member "{ \"$VETH\" . $mark }" 2>/dev/null || true
    fi
}

case $ACTION in
    add)
        [[ $# -eq 3 ]] || usage
        GROUP=$3
        # The group number becomes a 32-bit packet mark; 0 means "no group".
        if [[ ! $GROUP =~ ^[1-9][0-9]{0,9}$ ]] || (( GROUP > 4294967295 )); then
            echo "net-isolate.sh: invalid group '$GROUP' (expected 1 to 4294967295)" >&2
            exit 2
        fi
        ensure_tables
        remove_port
        nft add element bridge "$TABLE" port_group "{ \"$VETH\" : $GROUP }"
        nft add element bridge "$TABLE" member "{ \"$VETH\" . $GROUP }"
        ;;
    remove)
        [[ $# -eq 2 ]] || usage
        if nft list table bridge "$TABLE" &>/dev/null; then
            remove_port
        fi
        ;;
    *)
        usage
        ;;
esac
