namespace Silo.Api.Models;

/// <summary>An Alpine package (apk).</summary>
public class PackageInfo
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Installed { get; set; }
    /// <summary>Installed on purpose (in /etc/apk/world), not only as a dependency.</summary>
    public bool Explicit { get; set; }
}

/// <summary>Body of POST /api/containers/{id}/packages.</summary>
public record InstallPackagesRequest(List<string> Packages);

/// <summary>Result of an install or a removal: apk's output and the new package list.</summary>
public class PackageChangeResult
{
    public string Output { get; set; } = "";
    public List<PackageInfo> Installed { get; set; } = [];
}
