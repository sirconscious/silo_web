namespace Silo.Api.Models;

/// <summary>Body of POST /api/containers. Every field is optional (engine defaults).</summary>
public record CreateContainerRequest(
    string? Hostname,
    string? Memory,
    int? CpuPercent,
    int? MaxPids,
    string? Ip);

/// <summary>Body of PATCH /api/containers/{id}/limits. Only the given fields change.</summary>
public record UpdateLimitsRequest(
    string? Memory,
    int? CpuPercent,
    int? MaxPids);
