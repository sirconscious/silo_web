// Container.cs - the only class of Silo.
//
// Vendored from https://github.com/sirconscious/Silo-2 (commit 369f484),
// src/Silo/Container.cs. Changes for the web API, all marked "API:":
//   - Container.Load(...) rebuilds a container object from a saved record,
//     because the constructor always makes a new random ID.
//   - IsStarted is public, so callers know whether Start() already ran.
//   - Resume() starts a stopped container again (resume.sh), because
//     start.sh refuses a container whose files already exist.
//   - UsedIps() is public, so the API can reserve an IP before Start().
//   - Hostname and memory checks end with \z instead of $ (a final "\n"
//     passed before).
//   - Packages() runs packages.sh (apk list/search/add/del inside the
//     container) and returns its output instead of only checking it.
//   - OpenShell() runs shell.sh on a pseudo-terminal (Pty.cs) for the web
//     shell, instead of the API's own terminal (ShellSession.cs).
//   - Isolate() / Unisolate() run net-isolate.sh: containers of different
//     groups can't reach each other on the shared bridge.
//   - A failed script throws EngineException with the reason the script
//     gave ("silo-error: <code>", see helpers/common.sh), so the API can
//     tell the user what went wrong in plain words. Start() also uses it
//     for IP conflicts. OomKills reads the cgroup's out-of-memory counter.
//
// Core rule: C# organizes, bash acts. This class stores the settings, checks
// they are valid, and calls the helper scripts in the right order. The
// scripts do all the Linux work (copying files, cgroups, namespaces, killing
// processes).
//
// Why? The .NET runtime always runs several threads (garbage collector, thread
// pool...). Creating namespaces or forking from a multithreaded process is
// unsafe: the child gets a copy of only one thread, possibly while another
// thread held a lock, and the kernel even refuses some namespace changes
// (like a new user namespace) to multithreaded processes. Each script runs as
// a separate, single-threaded bash process, so the problem never happens.
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Silo;

public class Container
{
    // The helpers/ folder is copied next to the executable at build/publish time.
    private static readonly string Helpers = Path.Combine(AppContext.BaseDirectory, "helpers");

    // One folder per container. start.sh saves each container's IP in <id>/ip.
    private const string ContainersDir = "/var/lib/silo/containers";

    // Set by Start(). The hostname can only change before this.
    private bool _started;

    /// <summary>12 lowercase hex characters, e.g. "3f9a1c2b7d4e".</summary>
    public string Id { get; }

    /// <summary>Hostname inside the container.</summary>
    public string Hostname { get; private set; } = "silo";

    /// <summary>Memory limit in cgroup format: "100M", "1G", or "max".</summary>
    public string Memory { get; private set; } = "100M";

    /// <summary>Percent of one CPU core, 1 to 100.</summary>
    public int CpuPercent { get; private set; } = 50;

    /// <summary>Maximum number of processes, at least 1.</summary>
    public int MaxPids { get; private set; } = 20;

    /// <summary>IP address, 10.0.0.2 to 10.0.0.254. Empty until set, or picked by Start().</summary>
    public string Ip { get; private set; } = "";

    /// <summary>
    /// API: how many times the kernel killed a process of this container for
    /// going over its memory limit (the oom_kill counter of memory.events).
    /// 0 if the cgroup doesn't exist. resume.sh makes a new cgroup, so it
    /// counts since the last start.
    /// </summary>
    public int OomKills
    {
        get
        {
            try
            {
                string events = File.ReadAllText($"/sys/fs/cgroup/silo/{Id}/memory.events");
                foreach (string line in events.Split('\n'))
                {
                    string[] parts = line.Split(' ');
                    if (parts.Length == 2 && parts[0] == "oom_kill" && int.TryParse(parts[1], out int n))
                    {
                        return n;
                    }
                }
            }
            catch (IOException)
            {
                // no cgroup (never started, deleted, or after a reboot)
            }
            catch (UnauthorizedAccessException)
            {
            }
            return 0;
        }
    }

    /// <summary>
    /// True if the container's cgroup has at least one process. The kernel
    /// lists every process of a cgroup in its cgroup.procs file, so a missing
    /// or empty file means nothing is running.
    /// </summary>
    public bool IsRunning
    {
        get
        {
            string procs = $"/sys/fs/cgroup/silo/{Id}/cgroup.procs";
            return File.Exists(procs) && File.ReadAllText(procs).Trim().Length > 0;
        }
    }

    public Container()
    {
        // A GUID without dashes is 32 lowercase hex characters. 12 are short to
        // type and still practically never collide. Because the ID is always
        // made here, every script receives a safe ID (no "../" possible).
        Id = Guid.NewGuid().ToString("N")[..12];
    }

    // API: used by Load(). The ID is checked here, since it no longer comes
    // from the GUID above.
    private Container(string id)
    {
        if (!Regex.IsMatch(id, "^[0-9a-f]{12}\\z"))
        {
            throw new ArgumentException($"invalid id '{id}' (expected 12 lowercase hex characters)");
        }
        Id = id;
    }

    /// <summary>
    /// API: rebuilds a container from a saved record (the constructor always
    /// makes a new ID). Every value goes through the same checks as the
    /// setters. The IP is not checked against the used IPs: this container
    /// may be the one using it.
    /// </summary>
    public static Container Load(string id, string hostname, string memory, int cpu, int pids, string ip, bool started)
    {
        var c = new Container(id);
        c.SetHostname(hostname);
        if (ip != "")
        {
            c.CheckIpFormat(ip);
            c.Ip = ip;
        }
        // Set the limits before _started, so they are only stored, never
        // applied: Load() must not touch a running container.
        c.Memory = ValidMemory(memory);
        c.CpuPercent = ValidCpu(cpu);
        c.MaxPids = ValidPids(pids);
        c._started = started;
        return c;
    }

    /// <summary>API: true once Start() ran (the container's files exist).</summary>
    public bool IsStarted => _started;

    /// <summary>Sets the hostname. Only before Start(): it is applied when the container starts.</summary>
    public void SetHostname(string name)
    {
        if (_started)
        {
            throw new InvalidOperationException("the hostname can only be set before Start()");
        }
        // API: \z instead of $, so "web\n" is refused (see CheckIpFormat).
        // Hostname rules: 1 to 63 characters, letters, digits, '-' and '.', not starting with '-'.
        if (!Regex.IsMatch(name, "^[A-Za-z0-9.][A-Za-z0-9.-]{0,62}\\z"))
        {
            throw new ArgumentException(
                $"invalid hostname '{name}' (1 to 63 letters, digits, '-' or '.', not starting with '-')");
        }
        Hostname = name;
    }

    /// <summary>Sets the memory limit ("100M", "1G", "max"...). Applied immediately if running.</summary>
    public void SetMemory(string value)
    {
        // A positive number (no leading 0, so "0" and "0M" are refused) with an
        // optional K, M or G suffix, or "max" for no limit.
        Memory = ValidMemory(value);
        ApplyLimitsIfRunning();
    }

    /// <summary>Sets the CPU limit in percent of one core. Applied immediately if running.</summary>
    public void SetCpu(int percent)
    {
        CpuPercent = ValidCpu(percent);
        ApplyLimitsIfRunning();
    }

    /// <summary>Sets the maximum number of processes. Applied immediately if running.</summary>
    public void SetPids(int max)
    {
        MaxPids = ValidPids(max);
        ApplyLimitsIfRunning();
    }

    /// <summary>Sets the IP address (10.0.0.2 to 10.0.0.254, not used by another container). Only before Start().</summary>
    public void SetIp(string ip)
    {
        if (_started)
        {
            throw new InvalidOperationException("the IP can only be set before Start()");
        }
        // 10.0.0.0 is the network itself, 10.0.0.1 the bridge (the containers'
        // router) and 10.0.0.255 broadcast, so 2 to 254 are left. No leading
        // zeros, so "10.0.0.05" is refused. \z instead of $: in .NET, $ also
        // matches before a final "\n", so "10.0.0.2\n" would pass.
        CheckIpFormat(ip);
        if (UsedIps().Contains(ip))
        {
            throw new ArgumentException($"ip {ip} is already used by another container");
        }
        Ip = ip;
    }

    /// <summary>Creates and starts the container in the background.</summary>
    public void Start()
    {
        if (_started)
        {
            throw new InvalidOperationException($"container {Id} was already started");
        }

        HashSet<string> used = UsedIps();
        if (Ip == "")
        {
            // No IP chosen: take the lowest free one.
            Ip = Enumerable.Range(2, 253).Select(n => $"10.0.0.{n}").FirstOrDefault(ip => !used.Contains(ip))
                ?? throw new EngineException("start", "no_free_ip", "no free IP left (at most 253 containers)");
        }
        else if (used.Contains(Ip))
        {
            // Checked again: another container may have taken it since SetIp().
            throw new EngineException("start", "ip_in_use", $"ip {Ip} is already used by another container");
        }

        RunScript("start.sh", Id, Hostname, Memory, CpuPercent.ToString(), MaxPids.ToString(), Ip);
        _started = true;
    }

    /// <summary>
    /// API: starts a stopped container again. start.sh can't do it: it
    /// refuses a container whose files already exist. resume.sh reuses them
    /// (and recreates the cgroup and network if a reboot removed them).
    /// </summary>
    public void Resume()
    {
        if (!_started)
        {
            throw new InvalidOperationException($"container {Id} was never started (use Start())");
        }
        if (IsRunning)
        {
            throw new InvalidOperationException($"container {Id} is already running");
        }
        RunScript("resume.sh", Id, Hostname, Memory, CpuPercent.ToString(), MaxPids.ToString(), Ip);
    }

    /// <summary>Opens a shell inside the container. Returns when the user types "exit".</summary>
    public void Shell()
    {
        if (!IsRunning)
        {
            throw new InvalidOperationException($"container {Id} is not running");
        }
        // The exit code is ignored on purpose: "exit" returns the status of the
        // user's last command (e.g. 137 after a process was killed), which is
        // not a Silo error. If shell.sh itself fails, its message is already
        // on the terminal.
        RunScriptInteractive("shell.sh", Id);
    }

    /// <summary>
    /// API: opens a shell inside the running container on a new pty, for the
    /// web shell. The caller reads and writes the pty and must dispose the session.
    /// </summary>
    public ShellSession OpenShell(ushort cols, ushort rows)
    {
        if (!IsRunning)
        {
            throw new InvalidOperationException($"container {Id} is not running");
        }
        var pty = new Pty(cols, rows);
        try
        {
            // bash opens the pty's slave as stdin/stdout/stderr, env -i gives
            // the shell a clean environment (not the API's), and setsid
            // --ctty starts a new session with the pty as its controlling
            // terminal, so Ctrl+C and job control work. The values are
            // passed as $1..$3, never pasted into the command string.
            var info = new ProcessStartInfo("bash") { UseShellExecute = false };
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(
                "exec env -i PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin " +
                "HOME=/root TERM=xterm-256color " +
                "setsid --ctty --wait bash \"$2\" \"$3\" <>\"$1\" >&0 2>&0");
            info.ArgumentList.Add("silo-shell"); // $0
            info.ArgumentList.Add(pty.SlavePath);
            info.ArgumentList.Add(Path.Combine(Helpers, "shell.sh"));
            info.ArgumentList.Add(Id);
            Process process = Process.Start(info) ?? throw new Exception("could not start shell.sh");
            return new ShellSession(process, pty);
        }
        catch
        {
            pty.Dispose();
            throw;
        }
    }

    /// <summary>
    /// API: runs apk inside the running container (packages.sh). Returns the
    /// exit code and apk's output; the caller decides what a failure means
    /// (e.g. "no such package" is the user's mistake, not a Silo error).
    /// </summary>
    public (int ExitCode, string Output) Packages(string action, params string[] names)
    {
        if (!IsRunning)
        {
            throw new InvalidOperationException($"container {Id} is not running");
        }
        ProcessStartInfo info = MakeStartInfo("packages.sh", [Id, action, .. names]);
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        using Process process = Process.Start(info) ?? throw new Exception("could not start packages.sh");
        // Both pipes at once (see RunScript).
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            process.Kill(entireProcessTree: true);
            throw new Exception("packages.sh took more than 5 minutes");
        }
        Task.WaitAll(stdout, stderr);
        return (process.ExitCode, (stdout.Result + stderr.Result).Trim());
    }

    /// <summary>
    /// API: network isolation between groups (tenants). Every container is
    /// plugged into the same bridge; net-isolate.sh tags this container's
    /// bridge port with its group, and the bridge only forwards frames
    /// between ports of the same group. Needs the container's network (after
    /// Start or Resume). Safe to run again.
    /// </summary>
    public void Isolate(long group) => RunScript("net-isolate.sh", "add", Id, group.ToString());

    /// <summary>API: removes the container's port from the isolation rules (after Delete).</summary>
    public static void Unisolate(string id) => RunScript("net-isolate.sh", "remove", id);

    /// <summary>Kills everything in the container. Fine if already stopped.</summary>
    public void Stop() => RunScript("stop.sh", Id);

    /// <summary>Stops the container if needed, then removes its cgroup and files.</summary>
    public void Delete() => RunScript("delete.sh", Id);

    // The IPs of every existing container (running or stopped: a stopped
    // container keeps its IP until it is deleted). start.sh saves each one in
    // /var/lib/silo/containers/<id>/ip.
    public static HashSet<string> UsedIps()
    {
        var used = new HashSet<string>();
        if (!Directory.Exists(ContainersDir))
        {
            return used; // no container was ever created
        }
        foreach (string dir in Directory.GetDirectories(ContainersDir))
        {
            string file = Path.Combine(dir, "ip");
            if (File.Exists(file))
            {
                used.Add(File.ReadAllText(file).Trim());
            }
        }
        return used;
    }

    // The validation rules of the setters, shared with Load().
    private static string ValidMemory(string value)
    {
        // A positive number (no leading 0, so "0" and "0M" are refused) with an
        // optional K, M or G suffix, or "max" for no limit. \z: see CheckIpFormat.
        if (value != "max" && !Regex.IsMatch(value, "^[1-9][0-9]*[KMG]?\\z"))
        {
            throw new ArgumentException($"invalid memory '{value}' (examples: 100M, 1G, max)");
        }
        return value;
    }

    private static int ValidCpu(int percent) => percent is >= 1 and <= 100
        ? percent
        : throw new ArgumentException($"invalid cpu '{percent}' (must be 1 to 100)");

    private static int ValidPids(int max) => max >= 1
        ? max
        : throw new ArgumentException($"invalid pids '{max}' (must be at least 1)");

    private void CheckIpFormat(string ip)
    {
        // 10.0.0.0 is the network itself, 10.0.0.1 the bridge and 10.0.0.255
        // broadcast. \z instead of $: in .NET, $ also matches before a final "\n".
        Match match = Regex.Match(ip, @"^10\.0\.0\.([1-9][0-9]{0,2})\z");
        if (!match.Success || int.Parse(match.Groups[1].Value) is < 2 or > 254)
        {
            throw new ArgumentException($"invalid ip '{ip}' (must be 10.0.0.2 to 10.0.0.254)");
        }
    }

    // Cgroup limits can change while a container runs: the kernel applies a
    // new value as soon as it is written.
    private void ApplyLimitsIfRunning()
    {
        if (IsRunning)
        {
            RunScript("set-limits.sh", Id, Memory, CpuPercent.ToString(), MaxPids.ToString());
        }
    }

    // Runs "bash <helpers>/<script> args...", captures its output, and throws if it fails.
    private static void RunScript(string script, params string[] args)
    {
        ProcessStartInfo info = MakeStartInfo(script, args);
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;

        using Process process = Process.Start(info)
            ?? throw new Exception($"could not start {script}");

        // Read stdout and stderr at the same time. If we read one to the end
        // first while the script fills the other pipe (its buffer is ~64 KB),
        // the script blocks on its write and we block on our read: a deadlock.
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(stdout, stderr);

        if (process.ExitCode != 0)
        {
            throw EngineException.FromScript(script, process.ExitCode, stderr.Result);
        }
    }

    // Same, but connected to the user's terminal (nothing redirected), so the
    // user can type into the script. Used by Shell(). Returns the exit code
    // instead of throwing, because the caller decides what it means.
    private static int RunScriptInteractive(string script, params string[] args)
    {
        using Process process = Process.Start(MakeStartInfo(script, args))
            ?? throw new Exception($"could not start {script}");
        process.WaitForExit();
        return process.ExitCode;
    }

    // Running through "bash" means the scripts don't need the executable bit.
    // ArgumentList passes each argument separately (never one big string), so
    // a space or quote in a value can't split it or inject extra arguments.
    private static ProcessStartInfo MakeStartInfo(string script, string[] args)
    {
        var info = new ProcessStartInfo("bash") { UseShellExecute = false };
        info.ArgumentList.Add(Path.Combine(Helpers, script));
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        return info;
    }
}

/// <summary>
/// API: an engine action failed. <see cref="Code"/> says why, in a word the
/// API can explain to the user: the reason a helper script printed as
/// "silo-error: &lt;code&gt;" (see helpers/common.sh), or "script_failed" when
/// it gave none. <see cref="Output"/> is the script's stderr without those
/// lines: the raw details.
/// </summary>
public class EngineException(string script, string code, string output, int exitCode = 0)
    : Exception(exitCode == 0 ? output : $"{script} failed (exit code {exitCode}): {output}")
{
    private const string Marker = "silo-error:";

    /// <summary>The script ("start.sh") or engine step ("start") that failed.</summary>
    public string Script { get; } = script;

    public string Code { get; } = code;

    public string Output { get; } = output;

    public int ExitCode { get; } = exitCode;

    /// <summary>Reads the reason out of a failed script's stderr.</summary>
    public static EngineException FromScript(string script, int exitCode, string stderr)
    {
        string? code = null;
        var raw = new List<string>();
        foreach (string line in stderr.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith(Marker, StringComparison.Ordinal))
            {
                // The first reason wins: the innermost script knows the most.
                code ??= trimmed[Marker.Length..].Trim();
                continue;
            }
            raw.Add(line.TrimEnd());
        }
        if (string.IsNullOrEmpty(code) || !Regex.IsMatch(code, "^[a-z_]{1,40}\\z"))
        {
            code = "script_failed";
        }
        return new EngineException(script, code, string.Join('\n', raw).Trim(), exitCode);
    }
}
