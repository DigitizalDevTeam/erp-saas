namespace ErpPos.Platform.Contracts;

/// <summary>
/// What a server (Hub) says about itself — shown on the server connection card
/// and returned to PCs that discover it on the LAN (PLAN §2.3).
/// </summary>
/// <param name="ServerId">Stable ID; clients follow this, not the IP, when the server's IP changes.</param>
/// <param name="ServerName">Usually the Windows computer name, e.g. SHOP-MAIN.</param>
/// <param name="ProductName">Product name from Directory.Build.props (ERPPOS for now).</param>
/// <param name="AppVersion">Hub version; clients use it for the version check.</param>
/// <param name="ApiVersion">Highest API version the Hub serves, e.g. "v1".</param>
/// <param name="Port">HTTPS/HTTP port of the Hub API (default 5080).</param>
/// <param name="Addresses">All IPv4 LAN addresses of the server PC.</param>
public sealed record ServerInfo(
    Guid ServerId,
    string ServerName,
    string ProductName,
    string AppVersion,
    string ApiVersion,
    int Port,
    IReadOnlyList<string> Addresses);
