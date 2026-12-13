using Npgsql;
using Silo;
using Silo.Api.Dao;
using Silo.Api.Models;

namespace Silo.Api.Services;

/// <summary>
/// Joins the engine (Silo's Container class, which acts on Linux) and the
/// DAOs (which remember the containers in Postgres). Controllers only talk to
/// this class.
/// </summary>
public class ContainerService(IContainerDao containers, IEventDao events, ILogger<ContainerService> logger)
{
    // One action at a time, for every container. Simple, and it makes the IP
    // choice safe (two creates can't pick the same free IP), and keeps the DB
    // and the engine in step. Actions take about a second at most.
    private static readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>Every container (groupId null: site admins) or the containers of one group.</summary>
    public async Task<List<ContainerRecord>> ListAsync(long? groupId = null)
    {
        await Lock.WaitAsync();
        try
        {
            List<ContainerRecord> all = await containers.GetAllAsync(groupId);
            foreach (ContainerRecord record in all)
            {
                await SyncStatusAsync(record);
            }
            return all;
        }
        finally
        {
            Lock.Release();
        }
    }

    public async Task<ContainerRecord> GetAsync(string id)
    {
        await Lock.WaitAsync();
        try
        {
            return await LoadAsync(id);
        }
        finally
        {
            Lock.Release();
        }
    }

    public async Task<List<ContainerEvent>> GetEventsAsync(string id, int limit)
    {
        await GetAsync(id); // 404 if the container doesn't exist
        return await events.GetByContainerAsync(id, Math.Clamp(limit, 1, 500));
    }

    /// <summary>
    /// Saves a new container (status "created") in a group. Nothing runs
    /// until Start. The group's quota is checked here, under the lock, so
    /// two creates at once can't both take the last place.
    /// </summary>
    public async Task<ContainerRecord> CreateAsync(GroupRecord group, CreateContainerRequest request)
    {
        await Lock.WaitAsync();
        try
        {
            int count = await containers.CountByGroupAsync(group.Id);
            if (count >= group.MaxContainers)
            {
                throw new QuotaException(
                    $"the group {group.Name} already has {count} of its {group.MaxContainers} containers");
            }

            // The engine checks every value (ArgumentException -> 400).
            // Values left out get the engine's default, lowered to the quota.
            var c = new Container();
            if (request.Hostname != null) c.SetHostname(request.Hostname);
            c.SetMemory(request.Memory ?? Quotas.DefaultMemory(group, c.Memory));
            c.SetCpu(request.CpuPercent ?? Math.Min(c.CpuPercent, group.MaxCpuPercent));
            c.SetPids(request.MaxPids ?? Math.Min(c.MaxPids, group.MaxPids));
            Quotas.CheckMinimum(c.Memory);
            Quotas.Check(group, c.Memory, c.CpuPercent, c.MaxPids);

            // The IP is reserved now, not at Start: the engine only knows the
            // IPs of started containers, and the DB also knows the created ones.
            HashSet<string> dbIps = await containers.GetUsedIpsAsync();
            if (request.Ip != null)
            {
                if (dbIps.Contains(request.Ip))
                {
                    throw new ArgumentException($"ip {request.Ip} is already used by another container");
                }
                c.SetIp(request.Ip); // checks the format and the started containers
            }
            else
            {
                HashSet<string> diskIps = Container.UsedIps();
                string ip = Enumerable.Range(2, 253).Select(n => $"10.0.0.{n}")
                    .FirstOrDefault(ip => !dbIps.Contains(ip) && !diskIps.Contains(ip))
                    ?? throw new InvalidOperationException("no free IP left (at most 253 containers)");
                c.SetIp(ip);
            }

            var record = new ContainerRecord
            {
                Id = c.Id,
                Hostname = c.Hostname,
                Memory = c.Memory,
                CpuPercent = c.CpuPercent,
                MaxPids = c.MaxPids,
                Ip = c.Ip,
                Status = ContainerStatus.Created,
                GroupId = group.Id,
                GroupName = group.Name,
            };
            await containers.InsertAsync(record);
            await events.InsertAsync(record.Id, "created",
                $"hostname={record.Hostname} memory={record.Memory} cpu={record.CpuPercent}% pids={record.MaxPids} ip={record.Ip}");
            return record;
        }
        finally
        {
            Lock.Release();
        }
    }

    /// <summary>Starts a created container, or starts a stopped one again (same files and IP).</summary>
    public Task<ContainerRecord> StartAsync(string id) => RunActionAsync(id, "started", (record, c) =>
    {
        if (record.Status == ContainerStatus.Running)
        {
            throw new InvalidOperationException($"container {id} is already running");
        }
        RequireRoot();
        if (c.IsStarted)
        {
            c.Resume();
        }
        else
        {
            c.Start();
        }
        // Its network port only talks to the ports of its own group. Without
        // that rule it can't reach any container (fail closed), so a failure
        // here stops it again rather than leaving it half connected.
        try
        {
            c.Isolate(record.GroupId);
        }
        catch
        {
            try { c.Stop(); } catch (Exception e) { logger.LogError(e, "could not stop {Id} after a network failure", id); }
            throw;
        }
        record.Status = ContainerStatus.Running;
        record.StartedAt = DateTime.UtcNow;
        return "";
    });

    /// <summary>Kills every process of the container. Its files and IP are kept.</summary>
    public Task<ContainerRecord> StopAsync(string id) => RunActionAsync(id, "stopped", (record, c) =>
    {
        if (record.Status != ContainerStatus.Running)
        {
            throw new InvalidOperationException($"container {id} is not running");
        }
        RequireRoot();
        c.Stop();
        record.Status = ContainerStatus.Stopped;
        record.StoppedAt = DateTime.UtcNow;
        return "";
    });

    /// <summary>Changes the limits, within the group's quota. Applied immediately if the container is running.</summary>
    public Task<ContainerRecord> UpdateLimitsAsync(string id, GroupRecord group, UpdateLimitsRequest request) =>
        RunActionAsync(id, "limits_updated", (record, c) =>
        {
            if (request.Memory == null && request.CpuPercent == null && request.MaxPids == null)
            {
                throw new ArgumentException("give at least one of memory, cpuPercent, maxPids");
            }
            if (request.Memory != null) Quotas.CheckMinimum(request.Memory);
            Quotas.Check(group, request.Memory ?? record.Memory,
                request.CpuPercent ?? record.CpuPercent, request.MaxPids ?? record.MaxPids);
            if (record.Status == ContainerStatus.Running)
            {
                RequireRoot();
            }
            // Each setter checks its value and writes to the cgroup if running.
            if (request.Memory != null) c.SetMemory(request.Memory);
            if (request.CpuPercent != null) c.SetCpu(request.CpuPercent.Value);
            if (request.MaxPids != null) c.SetPids(request.MaxPids.Value);
            record.Memory = c.Memory;
            record.CpuPercent = c.CpuPercent;
            record.MaxPids = c.MaxPids;
            return $"memory={c.Memory} cpu={c.CpuPercent}% pids={c.MaxPids}";
        });

    /// <summary>Stops the container if needed, removes it from the system, then from the DB.</summary>
    public async Task DeleteAsync(string id)
    {
        await Lock.WaitAsync();
        try
        {
            ContainerRecord record = await LoadAsync(id);
            if (record.Status != ContainerStatus.Created)
            {
                // A created container has nothing on disk yet: only the row.
                RequireRoot();
                try
                {
                    ToEngine(record).Delete();
                    Container.Unisolate(id);
                }
                catch (EngineException e)
                {
                    ContainerActionException error = EngineErrors.Explain(e, record);
                    logger.LogError(e, "delete failed for container {Id}", id);
                    await events.InsertAsync(id, "error", $"delete failed: {EngineErrors.ForLog(error)}");
                    throw error;
                }
                catch (Exception e)
                {
                    await events.InsertAsync(id, "error", $"delete failed: {e.Message}");
                    throw;
                }
            }
            await containers.DeleteAsync(id); // its events go with it (ON DELETE CASCADE)
        }
        finally
        {
            Lock.Release();
        }
    }

    /// <summary>
    /// Opens a shell inside a running container (web shell) and logs it.
    /// The caller owns the session and must call ShellClosedAsync at the end.
    /// </summary>
    public async Task<ShellSession> OpenShellAsync(string id, ushort cols, ushort rows)
    {
        await Lock.WaitAsync();
        try
        {
            ContainerRecord record = await LoadAsync(id);
            if (record.Status != ContainerStatus.Running)
            {
                throw new InvalidOperationException($"container {id} is not running");
            }
            RequireRoot();
            ShellSession shell = ToEngine(record).OpenShell(cols, rows);
            await events.InsertAsync(id, "shell_opened", "web shell");
            return shell;
        }
        finally
        {
            Lock.Release();
        }
    }

    /// <summary>
    /// Stops every running container of a group (when an admin suspends or
    /// rejects it). Returns how many were stopped; failures are logged.
    /// </summary>
    public async Task<int> StopGroupAsync(long groupId)
    {
        int stopped = 0;
        foreach (ContainerRecord r in await ListAsync(groupId))
        {
            if (r.Status != ContainerStatus.Running) continue;
            try
            {
                await StopAsync(r.Id);
                stopped++;
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "could not stop {Id} of group {Group}", r.Id, groupId);
            }
        }
        return stopped;
    }

    /// <summary>
    /// At startup: puts every started container back in its group's network
    /// rules (they are lost on reboot, and containers made before groups
    /// existed never had any). Needs root; skipped otherwise.
    /// </summary>
    public async Task RestoreIsolationAsync()
    {
        if (!Environment.IsPrivilegedProcess) return;
        foreach (ContainerRecord r in await containers.GetAllAsync(null))
        {
            if (r.Status == ContainerStatus.Created) continue;
            try
            {
                ToEngine(r).Isolate(r.GroupId);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "could not restore the network isolation of {Id}", r.Id);
            }
        }
    }

    /// <summary>Logs the end of a web shell. The container may be gone by then.</summary>
    public async Task ShellClosedAsync(string id, string reason)
    {
        try
        {
            await events.InsertAsync(id, "shell_closed", reason);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            // the container was deleted while the shell was open
        }
    }

    // Loads the record and the engine object, runs the action, saves the
    // record and logs an event. If the action fails, an "error" event is
    // logged and the exception goes up to the controller.
    private async Task<ContainerRecord> RunActionAsync(
        string id, string eventType, Func<ContainerRecord, Container, string> action)
    {
        await Lock.WaitAsync();
        try
        {
            ContainerRecord record = await LoadAsync(id);
            string message;
            try
            {
                message = action(record, ToEngine(record));
            }
            catch (EngineException e)
            {
                // The engine said why: log it, then tell the user in plain words.
                ContainerActionException error = EngineErrors.Explain(e, record);
                logger.LogError(e, "{Event} failed for container {Id} ({Code})", eventType, id, error.Code);
                await events.InsertAsync(id, "error", $"{eventType}: {EngineErrors.ForLog(error)}");
                throw error;
            }
            catch (Exception e) when (e is not ArgumentException and not InvalidOperationException and not NotRootException)
            {
                // A script failed: keep a trace. (Bad input is not logged.)
                logger.LogError(e, "{Event} failed for container {Id}", eventType, id);
                await events.InsertAsync(id, "error", $"{eventType}: {e.Message}");
                throw;
            }
            await containers.UpdateAsync(record);
            await events.InsertAsync(id, eventType, message);
            return record;
        }
        finally
        {
            Lock.Release();
        }
    }

    // The record with its status checked against the system.
    private async Task<ContainerRecord> LoadAsync(string id)
    {
        ContainerRecord record = await containers.GetByIdAsync(id)
            ?? throw new NotFoundException($"container {id} not found");
        await SyncStatusAsync(record);
        return record;
    }

    // The DB can be wrong: after a reboot every container is gone from memory,
    // and a container's processes can die on their own (e.g. out of memory).
    // The cgroup's process list is the truth, so the DB follows it.
    private async Task SyncStatusAsync(ContainerRecord record)
    {
        if (record.Status == ContainerStatus.Created)
        {
            return;
        }
        string actual = ToEngine(record).IsRunning ? ContainerStatus.Running : ContainerStatus.Stopped;
        if (actual == record.Status)
        {
            return;
        }
        record.Status = actual;
        string message = $"found {actual} on the system (reboot, crash, or a change outside the API)";
        if (actual == ContainerStatus.Stopped)
        {
            record.StoppedAt = DateTime.UtcNow;
            // The kernel's out-of-memory killer is the usual "crash".
            int kills = ToEngine(record).OomKills;
            if (kills > 0)
            {
                message = $"found stopped, most likely out of memory: the kernel killed {kills} process(es) for going over its memory limit ({record.Memory}). Raise the memory in Limits before starting it again.";
            }
        }
        await containers.UpdateAsync(record);
        await events.InsertAsync(record.Id, "status_changed", message);
    }

    private static Container ToEngine(ContainerRecord r) =>
        Container.Load(r.Id, r.Hostname, r.Memory, r.CpuPercent, r.MaxPids, r.Ip,
            started: r.Status != ContainerStatus.Created);

    private static void RequireRoot()
    {
        if (!Environment.IsPrivilegedProcess)
        {
            throw new NotRootException();
        }
    }
}
