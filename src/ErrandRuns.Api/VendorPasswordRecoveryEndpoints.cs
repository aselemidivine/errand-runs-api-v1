using ErrandRuns.Application;
using ErrandRuns.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace ErrandRuns.Api;

internal static class VendorPasswordRecoveryEndpoints
{
    public static void Map(RouteGroupBuilder auth)
    {
        auth.MapPost("/vendors/forgot-password", RequestReset)
            .WithSummary("Email a password reset link for a vendor")
            .Produces(202).ProducesProblem(503)
            .AllowAnonymous();
    }

    private static async Task<IResult> RequestReset(ForgotPassword request, UserManager<ApplicationUser> users,
        AccountEmailNotifications email, IConfiguration configuration, IHostEnvironment environment,
        IOptions<DataProtectionTokenProviderOptions> tokenOptions, CancellationToken ct)
    {
        var configured = configuration["VendorDashboard:Origin"];
        var origin = configured ?? (environment.IsDevelopment() ? "http://localhost:3000" : null);
        if (!email.IsEnabled || !Uri.TryCreate(origin, UriKind.Absolute, out var dashboard) ||
            (dashboard.Scheme != Uri.UriSchemeHttps && !(environment.IsDevelopment() && dashboard.IsLoopback &&
                dashboard.Scheme == Uri.UriSchemeHttp)) ||
            dashboard.UserInfo.Length > 0 || dashboard.AbsolutePath != "/" ||
            dashboard.Query.Length > 0 || dashboard.Fragment.Length > 0)
            throw new ExternalServiceException("Vendor password reset email is not configured.", statusCode: 503);

        if (string.IsNullOrWhiteSpace(request.Email)) return Results.Accepted();
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null || user.IsDisabled || user.Email is not { Length: > 0 } address ||
            !await users.IsInRoleAsync(user, "Vendor"))
            return Results.Accepted();

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var link = new UriBuilder(dashboard)
        {
            Path = "/reset-password",
            Fragment = $"email={Uri.EscapeDataString(address)}&token={Uri.EscapeDataString(token)}"
        }.Uri.AbsoluteUri;
        var validityMinutes = (int)tokenOptions.Value.TokenLifespan.TotalMinutes;
        await email.Send(address, ErrandEmailTemplates.VendorPasswordReset(link, validityMinutes, user.DisplayName), ct);
        return Results.Accepted();
    }
}
