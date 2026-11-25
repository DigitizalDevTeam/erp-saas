using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ErpPos.Identity.Contracts;

namespace ErpPos.Desktop.Services;

/// <summary>Setup + login calls to the Hub. Holds the session token after login.</summary>
public sealed class IdentityApi(HttpClient http, DeviceConfigStore config)
{
    public string? Token { get; private set; }

    public LoginResult? Session { get; private set; }

    private Uri Server => config.Current.ServerUri
        ?? throw new InvalidOperationException("No server selected.");

    public async Task<SetupStatus?> GetSetupStatusAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<SetupStatus>(new Uri(Server, IdentityRoutes.SetupStatus), ct).ConfigureAwait(false);

    public async Task<SetupResult> RunSetupAsync(SetupRequest request, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync(new Uri(Server, IdentityRoutes.Setup), request, ct)
            .ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<SetupResult>(ct).ConfigureAwait(false)
            ?? new SetupResult(false, null, "setup.failed", null);
    }

    public async Task<IReadOnlyList<LoginTile>> GetTilesAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<LoginTile>>(new Uri(Server, IdentityRoutes.LoginUsers), ct).ConfigureAwait(false)
        ?? [];

    public async Task<LoginResult> LoginAsync(Guid userId, string pin, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync(new Uri(Server, IdentityRoutes.Login), new LoginRequest(userId, pin), ct)
            .ConfigureAwait(false);
        var result = await response.Content.ReadFromJsonAsync<LoginResult>(ct).ConfigureAwait(false)
            ?? LoginResult.Failed("login.failed");
        if (result.Success)
        {
            Token = result.Token;
            Session = result;
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        }

        return result;
    }

    /// <summary>Switch user / idle lock: forget the session on this PC (LOGIN-POS-SECURITY §3.2).</summary>
    public void Logout()
    {
        Token = null;
        Session = null;
        http.DefaultRequestHeaders.Authorization = null;
    }
}
