namespace Silo.Api.Services;

/// <summary>No container has this ID. Returned as 404.</summary>
public class NotFoundException(string message) : Exception(message);

/// <summary>The engine needs root and the API isn't running as root. Returned as 503.</summary>
public class NotRootException()
    : Exception("this action needs root: run the API with sudo (see README)");

/// <summary>A WebSocket from a web page not listed in Cors:Origins. Returned as 403.</summary>
public class ForbiddenOriginException(string origin)
    : Exception($"origin {origin} is not allowed (see Cors:Origins in appsettings.json)");
