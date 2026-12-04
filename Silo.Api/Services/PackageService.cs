using System.Text.RegularExpressions;
using Silo.Api.Dao;
using Silo.Api.Models;

namespace Silo.Api.Services;

/// <summary>
/// Alpine packages inside running containers: the image only has BusyBox, so
/// this is how users get bash, curl, htop, vim... The engine runs apk
/// (packages.sh); this class checks the input, parses apk's output and logs
/// installs and removals as events.
///
/// apk can take a while (downloads), so it does NOT hold ContainerService's
/// lock: other containers stay usable. apk has its own lock per container.
/// </summary>
public partial class PackageService(ContainerService containers, IEventDao events)
{
    private const int MaxPackages = 20;

    /// <summary>The base system: removing these would break the container or apk itself.</summary>
    public static readonly HashSet<string> Protected =
        ["alpine-base", "alpine-baselayout", "alpine-baselayout-data", "alpine-keys", "apk-tools", "busybox", "musl"];

    // Same rule as packages.sh.
    [GeneratedRegex(@"^[a-z0-9][a-z0-9._+-]{0,99}\z")]
    private static partial Regex NameRegex();

    // "htop-3.3.0-r0": name, then a version that ends with -r<number>.
    [GeneratedRegex(@"^(?<name>.+)-(?<version>[^-]+-r\d+)$")]
    private static partial Regex NameVersionRegex();

    public async Task<List<PackageInfo>> ListAsync(string id)
    {
        Silo.Container c = await RunningAsync(id);
        (int code, string output) = await Task.Run(() => c.Packages("list"));
        if (code != 0) throw new PackageException("listing packages failed", output);
        return ParseList(output);
    }

    public async Task<List<PackageInfo>> SearchAsync(string id, string term)
    {
        term = term.Trim().ToLowerInvariant();
        CheckName(term, "search term");
        Silo.Container c = await RunningAsync(id);
        (int code, string output) = await Task.Run(() => c.Packages("search", term));
        if (code != 0) throw new PackageException("search failed", output);

        HashSet<string> installed = ParseList((await Task.Run(() => c.Packages("list"))).Output)
            .Select(p => p.Name).ToHashSet();
        var results = new List<PackageInfo>();
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // "htop-3.3.0-r0 - Interactive process viewer"
            int dash = line.IndexOf(" - ", StringComparison.Ordinal);
            if (dash < 0) continue;
            Match m = NameVersionRegex().Match(line[..dash]);
            if (!m.Success) continue;
            string name = m.Groups["name"].Value;
            results.Add(new PackageInfo
            {
                Name = name,
                Version = m.Groups["version"].Value,
                Description = line[(dash + 3)..].Trim(),
                Installed = installed.Contains(name),
            });
        }
        // Exact match first, then names containing the term, then the rest
        // (matched on the description). Docs and dev packages last.
        return results
            .OrderBy(p => p.Name == term ? 0 : p.Name.Contains(term) ? 1 : 2)
            .ThenBy(p => p.Name.EndsWith("-doc") || p.Name.EndsWith("-dev") ? 1 : 0)
            .ThenBy(p => p.Name.Length)
            .Take(50)
            .ToList();
    }

    public async Task<PackageChangeResult> InstallAsync(string id, List<string>? names)
    {
        List<string> list = CheckNames(names);
        Silo.Container c = await RunningAsync(id);
        (int code, string output) = await Task.Run(() => c.Packages("add", [.. list]));
        if (code != 0)
        {
            await events.InsertAsync(id, "error", $"install {string.Join(' ', list)} failed");
            throw new PackageException($"installing {string.Join(", ", list)} failed", output);
        }
        await events.InsertAsync(id, "packages_installed", string.Join(' ', list));
        return new PackageChangeResult { Output = output, Installed = await ListAsync(id) };
    }

    public async Task<PackageChangeResult> RemoveAsync(string id, string name)
    {
        List<string> list = CheckNames([name]);
        if (Protected.Contains(list[0]))
        {
            throw new ArgumentException($"{name} is part of the base system and can't be removed");
        }
        Silo.Container c = await RunningAsync(id);
        (int code, string output) = await Task.Run(() => c.Packages("del", [.. list]));
        if (code != 0)
        {
            throw new PackageException($"removing {name} failed", output);
        }
        await events.InsertAsync(id, "packages_removed", name);
        return new PackageChangeResult { Output = output, Installed = await ListAsync(id) };
    }

    // The engine object of a running container (404, 409 or 503 otherwise).
    private async Task<Silo.Container> RunningAsync(string id)
    {
        ContainerRecord r = await containers.GetAsync(id);
        if (r.Status != ContainerStatus.Running)
        {
            throw new InvalidOperationException($"container {id} is not running: start it to manage its packages");
        }
        if (!Environment.IsPrivilegedProcess)
        {
            throw new NotRootException();
        }
        return Silo.Container.Load(r.Id, r.Hostname, r.Memory, r.CpuPercent, r.MaxPids, r.Ip, started: true);
    }

    // "apk list --installed" lines, then "--- world", then one name per line.
    private static List<PackageInfo> ParseList(string output)
    {
        string[] parts = output.Split("--- world");
        HashSet<string> world = parts.Length > 1
            ? parts[1].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                // a world entry can carry a constraint, e.g. "bash>=5" or "curl@edge"
                .Select(w => Regex.Split(w, "[<>=~@]")[0]).ToHashSet()
            : [];
        var list = new List<PackageInfo>();
        foreach (string line in parts[0].Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // "busybox-1.36.1-r29 x86_64 {busybox} (GPL-2.0-only) [installed]"
            Match m = NameVersionRegex().Match(line.Split(' ')[0]);
            if (!m.Success) continue;
            string name = m.Groups["name"].Value;
            list.Add(new PackageInfo
            {
                Name = name,
                Version = m.Groups["version"].Value,
                Installed = true,
                Explicit = world.Contains(name),
            });
        }
        return list.OrderByDescending(p => p.Explicit).ThenBy(p => p.Name).ToList();
    }

    private static List<string> CheckNames(List<string>? names)
    {
        List<string> list = (names ?? []).Select(n => n.Trim().ToLowerInvariant())
            .Where(n => n != "").Distinct().ToList();
        if (list.Count == 0) throw new ArgumentException("give at least one package name");
        if (list.Count > MaxPackages) throw new ArgumentException($"at most {MaxPackages} packages at once");
        foreach (string n in list) CheckName(n, "package name");
        return list;
    }

    private static void CheckName(string name, string what)
    {
        if (!NameRegex().IsMatch(name))
        {
            throw new ArgumentException(
                $"invalid {what} '{name}': lowercase letters, digits and . _ + - only");
        }
    }
}
