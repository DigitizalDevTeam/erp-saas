namespace ErpPos.Platform.Contracts;

/// <summary>Hub API routes, shared so client and server can't drift apart.</summary>
public static class ApiRoutes
{
    public const string Version = "v1";
    public const string Base = "/api/" + Version;

    public const string Health = Base + "/health";
    public const string ServerInfo = Base + "/server-info";
}
