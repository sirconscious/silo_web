using System.Text.RegularExpressions;
using Silo;
using Silo.Api.Models;

namespace Silo.Api.Services;

/// <summary>
/// Turns an engine failure (a helper script's "silo-error: &lt;code&gt;",
/// see helpers/common.sh) into what the user reads: an HTTP status, a short
/// title and one sentence that says what happened and what to do. The raw
/// script output goes along as "output" for the details.
/// </summary>
public static partial class EngineErrors
{
    [GeneratedRegex(@"^[1-9][0-9]*\z")]
    private static partial Regex BareNumber();

    public static ContainerActionException Explain(EngineException e, ContainerRecord r)
    {
        string name = r.Hostname;
        string code = e.Code == "script_failed" ? DefaultCode(e.Script) : e.Code;
        (int status, string title, string message) = code switch
        {
            "out_of_memory" => (422, "Out of memory",
                $"{name} ran out of memory while starting: its memory limit is {MemoryText(r.Memory)}. "
                + "Raise it in Limits (64M or more is safe for most uses) and start it again."),
            "pids_limit" => (422, "Too many processes",
                $"{name} reached its limit of {r.MaxPids} processes while starting. "
                + "Raise Max processes in Limits and start it again."),
            "invalid_limit" => (422, "Limit refused",
                $"The kernel refused one of {name}'s limits (memory {r.Memory}, CPU {r.CpuPercent}%, "
                + $"{r.MaxPids} processes). Change it in Limits and try again."),
            "not_started" => (409, "Not started yet",
                $"{name} has never been started on this host, so there is nothing to change yet. "
                + "The new limits apply when it starts."),
            "image_missing" => (503, "Base image missing",
                "The Alpine image isn't installed on the host (/var/lib/silo/images/alpine). "
                + "Run scripts/setup-alpine.sh from the Silo-2 repo with sudo (see the README), then try again."),
            "files_missing" => (409, "Container files missing",
                $"{name}'s files are gone from /var/lib/silo/containers/{r.Id}, so it can't start again. "
                + "Delete it and create a new one."),
            "disk_full" => (507, "Disk full",
                "There isn't enough disk space on the host to copy the container's files. "
                + "Free some space (or delete unused containers) and try again."),
            "image_copy" => (500, "Couldn't copy the image",
                $"Copying the Alpine image for {name} failed. See the details below."),
            "cgroup_unavailable" => (503, "Cgroups unavailable",
                $"Silo couldn't create {name}'s cgroup. The host needs cgroups v2 with the cpu, memory "
                + "and pids controllers, and the API must run as root."),
            "network_setup" => (503, "Host network setup failed",
                "Silo couldn't set up the host network (bridge silo0 and NAT). "
                + "Check that iptables is installed (on Fedora: sudo dnf install iptables-nft)."),
            "network" => (500, "Network setup failed",
                $"Silo couldn't create {name}'s network (namespace, cable and IP {r.Ip}). See the details below."),
            "network_conflict" => (409, "Network left over",
                $"A network for {name} still exists from an earlier run. "
                + $"Remove it on the host (sudo ip netns del silo-{r.Id}) or restart the host, then try again."),
            "network_isolation" => (503, "Network isolation failed",
                $"{name} started, but its group's network rules couldn't be added, so it was stopped again "
                + "to stay isolated. Check that nftables is installed (on Fedora: sudo dnf install nftables)."),
            "already_exists" => (409, "Leftovers from an earlier run",
                $"Files, a cgroup or a network with {name}'s ID ({r.Id}) already exist on the host. "
                + "Delete the container and create a new one."),
            "ip_in_use" => (409, "IP already used",
                $"Another container already uses {r.Ip}. Delete this one and create it again with another IP."),
            "no_free_ip" => (409, "No free IP",
                "All 253 container IPs are taken. Delete a container you don't need and try again."),
            "stop_timeout" => (500, "Stop timed out",
                $"Some of {name}'s processes were still running after 5 seconds. Try Stop again."),
            "delete_busy" => (409, "Still in use",
                $"{name}'s files or cgroup are still in use. Wait a few seconds and delete it again."),
            "launch_failed" => (500, "Container didn't start",
                $"{name} stopped right after it was launched. Its log is in the details below."),
            "limits_failed" => (500, "Couldn't change the limits",
                $"Applying the new limits to {name} failed. See the details below."),
            _ => (500, "Engine error",
                $"The engine failed while working on {name}. See the details below."),
        };
        return new ContainerActionException(status, code, title, message, e.Output);
    }

    /// <summary>One line for the container's event log: the message, then the raw output (shortened).</summary>
    public static string ForLog(ContainerActionException e)
    {
        string raw = e.Output.ReplaceLineEndings(" | ");
        if (raw.Length > 1500) raw = raw[..1500] + "…";
        return raw.Length == 0 ? $"{e.Message} [{e.Code}]" : $"{e.Message} [{e.Code}] details: {raw}";
    }

    // Scripts that give no reason still say which step failed.
    private static string DefaultCode(string script) => script switch
    {
        "start.sh" or "resume.sh" => "launch_failed",
        "net-isolate.sh" => "network_isolation",
        "set-limits.sh" => "limits_failed",
        "stop.sh" => "stop_timeout",
        "delete.sh" => "delete_busy",
        _ => "script_failed",
    };

    // "20" is 20 bytes, which is what the cgroup got: say so.
    private static string MemoryText(string memory) => BareNumber().IsMatch(memory)
        ? $"{memory} bytes (a number without a unit is bytes: you probably meant {memory}M)"
        : memory;
}
