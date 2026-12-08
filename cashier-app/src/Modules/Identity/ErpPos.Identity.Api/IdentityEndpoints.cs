using ErpPos.Identity.Application;
using ErpPos.Identity.Contracts;
using ErpPos.Identity.Infrastructure;
using ErpPos.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ErpPos.Identity.Api;

public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services)
    {
        services.AddSingleton<IModuleModel, IdentityModel>();
        services.AddIdentityApplication();
        return services;
    }

    /// <summary>Login endpoints are anonymous by design: the tiles must show before anyone is logged in.</summary>
    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(IdentityRoutes.LoginUsers, async (Guid? branchId, LoginService login, CancellationToken ct) =>
                Results.Ok(await login.GetTilesAsync(branchId, ct).ConfigureAwait(false)))
            .AllowAnonymous();

        app.MapPost(IdentityRoutes.Login, async (LoginRequest request, LoginService login, CancellationToken ct) =>
                Results.Ok(await login.LoginAsync(request, ct).ConfigureAwait(false)))
            .AllowAnonymous();

        app.MapPost(IdentityRoutes.PasswordLogin, async (PasswordLoginRequest request, LoginService login, CancellationToken ct) =>
                Results.Ok(await login.PasswordLoginAsync(request, ct).ConfigureAwait(false)))
            .AllowAnonymous();

        return app;
    }
}
