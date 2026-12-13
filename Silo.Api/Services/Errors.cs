namespace Silo.Api.Services;

/// <summary>No container has this ID. Returned as 404.</summary>
public class NotFoundException(string message) : Exception(message);

/// <summary>The engine needs root and the API isn't running as root. Returned as 503.</summary>
public class NotRootException()
    : Exception("this action needs root: run the API with sudo (see README)");

/// <summary>A WebSocket from a web page not listed in Cors:Origins. Returned as 403.</summary>
public class ForbiddenOriginException(string origin)
    : Exception($"origin {origin} is not allowed (see Cors:Origins in appsettings.json)");

/// <summary>apk failed (unknown package, network...). Returned as 422 with apk's output.</summary>
public class PackageException(string message, string output) : Exception(message)
{
    public string Output { get; } = output;
}

/// <summary>Not logged in, or the login is no longer valid. Returned as 401.</summary>
public class UnauthorizedException(string message) : Exception(message);

/// <summary>Logged in, but the role doesn't allow it. Returned as 403.</summary>
public class ForbiddenException(string message) : Exception(message);

/// <summary>Something already exists or conflicts (email taken, owner can't leave...). Returned as 409.</summary>
public class ConflictException(string message) : Exception(message);

/// <summary>The group's quota doesn't allow it. Returned as 403 (forbidden by the quota).</summary>
public class QuotaException(string message) : Exception(message);

/// <summary>
/// An engine action failed for a reason the user can understand (out of
/// memory, missing image, network...). Built by EngineErrors from the
/// engine's EngineException. Returned with its own status, plus "code"
/// (stable, for the UI) and "output" (the raw script output).
/// </summary>
public class ContainerActionException(int status, string code, string title, string message, string output)
    : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public string Title { get; } = title;
    public string Output { get; } = output;
}
