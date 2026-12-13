using System.Text.RegularExpressions;
using Silo.Api.Models;

namespace Silo.Api.Services;

/// <summary>
/// A group's quota: how many containers, and the highest limits one
/// container may have. Checked on create and on every limits change.
/// </summary>
public static partial class Quotas
{
    // The engine's memory format: a number with an optional K, M or G, or "max".
    [GeneratedRegex(@"^([1-9][0-9]*)([KMG]?)\z")]
    private static partial Regex MemoryRegex();

    /// <summary>Bytes of a memory value ("100M" = 104857600, "max" = no limit).</summary>
    public static long MemoryBytes(string value)
    {
        if (value == "max") return long.MaxValue;
        Match m = MemoryRegex().Match(value);
        if (!m.Success || !long.TryParse(m.Groups[1].Value, out long n))
        {
            throw new ArgumentException($"invalid memory '{value}' (examples: 100M, 1G, max)");
        }
        long unit = m.Groups[2].Value switch { "K" => 1L << 10, "M" => 1L << 20, "G" => 1L << 30, _ => 1 };
        return n > long.MaxValue / unit ? long.MaxValue : n * unit;
    }

    /// <summary>
    /// The least memory a container may get. Starting one (bash, unshare,
    /// the mounts of init.sh) takes about 2 to 3 MB; below that the kernel
    /// kills it while it starts. A bare number is bytes, so "20" is refused
    /// here instead of failing at start.
    /// </summary>
    public const long MinMemoryBytes = 4L << 20;

    /// <summary>Throws ArgumentException (400) if a memory limit is too low to start a container.</summary>
    public static void CheckMinimum(string memory)
    {
        if (MemoryBytes(memory) >= MinMemoryBytes) return;
        string hint = memory.All(char.IsAsciiDigit)
            ? $" A number without a unit is bytes: did you mean {memory}M?"
            : "";
        throw new ArgumentException(
            $"memory {memory} is too little to start a container: use at least 4M (64M or more is safer).{hint}");
    }

    /// <summary>The engine's default memory, or the quota if it is lower.</summary>
    public static string DefaultMemory(GroupRecord group, string engineDefault) =>
        MemoryBytes(engineDefault) <= MemoryBytes(group.MaxMemory) ? engineDefault : group.MaxMemory;

    /// <summary>Throws QuotaException (403) if a limit is above the group's maximum.</summary>
    public static void Check(GroupRecord group, string memory, int cpuPercent, int maxPids)
    {
        var problems = new List<string>();
        if (MemoryBytes(memory) > MemoryBytes(group.MaxMemory))
            problems.Add($"memory {memory} (max {group.MaxMemory})");
        if (cpuPercent > group.MaxCpuPercent)
            problems.Add($"cpu {cpuPercent}% (max {group.MaxCpuPercent}%)");
        if (maxPids > group.MaxPids)
            problems.Add($"pids {maxPids} (max {group.MaxPids})");
        if (problems.Count > 0)
        {
            throw new QuotaException(
                $"over the quota of the group {group.Name}: {string.Join(", ", problems)} per container");
        }
    }

    /// <summary>Checks a quota an admin sets (the same rules as container limits).</summary>
    public static void Validate(GroupRecord g)
    {
        if (g.MaxContainers is < 0 or > 253) throw new ArgumentException("maxContainers must be 0 to 253");
        MemoryBytes(g.MaxMemory);
        if (g.MaxCpuPercent is < 1 or > 100) throw new ArgumentException("maxCpuPercent must be 1 to 100");
        if (g.MaxPids < 1) throw new ArgumentException("maxPids must be at least 1");
    }
}
