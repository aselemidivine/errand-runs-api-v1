using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

internal static class EmailVerificationEndpoints
{
    private const string TokenProvider = "ErrandRuns.EmailVerification";
    private const string TokenName = "PendingCode";
    private const int ValidityMinutes = 10;
    private const int ResendSeconds = 60;
    private const int MaxAttempts = 5;

    public static void Map(RouteGroupBuilder auth)
    {
        var verification = auth.MapGroup("/email-verification").RequireAuthorization();
        verification.MapPost("/request", SendCode)
            .RequireRateLimiting("email-verification-send")
            .WithSummary("Email a verification code to the signed-in account").Produces<EmailVerificationDispatch>(202).Produces(204).ProducesProblem(429);
        verification.MapPost("/resend", SendCode)
            .RequireRateLimiting("email-verification-send")
            .WithSummary("Send a new verification code after the cooldown").Produces<EmailVerificationDispatch>(202).Produces(204).ProducesProblem(429);
        verification.MapPost("/verify", VerifyCode)
            .RequireRateLimiting("email-verification-verify")
            .WithSummary("Verify the signed-in account's email").Produces(204).ProducesProblem(400);
    }

    private static async Task<IResult> SendCode(ICurrentUser current, UserManager<ApplicationUser> users,
        IAdminEmailSender email, IConfiguration configuration, IClock clock, HttpContext http, CancellationToken ct)
    {
        var user = await FindUser(current, users);
        if (user.EmailConfirmed) return Results.NoContent();
        if (!email.IsEnabled)
            throw new ExternalServiceException("Email verification delivery is not configured.", statusCode: 503);

        var now = clock.UtcNow;
        var pending = await FindCode(user, users);
        if (pending is not null && pending.SentAt.AddSeconds(ResendSeconds) > now)
        {
            var retryAfter = (int)Math.Ceiling((pending.SentAt.AddSeconds(ResendSeconds) - now).TotalSeconds);
            http.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
            var unit = retryAfter == 1 ? "second" : "seconds";
            return Results.Problem(statusCode: 429, title: "Verification code requested recently.",
                detail: $"Please wait {retryAfter} {unit} before requesting another code. Check your inbox or spam folder for the last email.",
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = "email_verification_cooldown",
                    ["retryAfterSeconds"] = retryAfter
                });
        }

        var id = Guid.NewGuid();
        string code;
        do { code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture); }
        while (pending is not null && SecurityCode.Verify(configuration, pending.Id, code, pending.Hash));
        var next = new PendingCode(id, user.Email!, SecurityCode.Hash(configuration, id, code), now,
            now.AddMinutes(ValidityMinutes), 0);
        await StoreCode(user, users, next);
        await email.Send([next.Address], ErrandEmailTemplates.OneTimeCode(code, ValidityMinutes, user.DisplayName), ct);
        var resent = http.Request.Path.Value?.TrimEnd('/').EndsWith("/resend", StringComparison.OrdinalIgnoreCase) == true;
        var maskedEmail = $"{next.Address[0]}***{next.Address[next.Address.LastIndexOf('@')..]}";
        var message = $"We sent a {(resent ? "new " : "")}six-digit verification code to {maskedEmail}. Check your inbox or spam folder. The code expires in {ValidityMinutes} minutes.";
        return Results.Accepted(value: new EmailVerificationDispatch(resent ? "resent" : "sent", message,
            maskedEmail, ResendSeconds, next.ExpiresAt));
    }

    private static async Task<IResult> VerifyCode(EmailVerificationCode request, ICurrentUser current,
        UserManager<ApplicationUser> users, IConfiguration configuration, IClock clock)
    {
        var user = await FindUser(current, users);
        if (user.EmailConfirmed) return Results.NoContent();

        var pending = await FindCode(user, users);
        if (request.Code is not { Length: 6 } || !request.Code.All(char.IsAsciiDigit) ||
            pending is null || pending.ExpiresAt <= clock.UtcNow || pending.FailedAttempts >= MaxAttempts)
            return InvalidCode();

        if (!SecurityCode.Verify(configuration, pending.Id, request.Code, pending.Hash))
        {
            await StoreCode(user, users, pending with { FailedAttempts = pending.FailedAttempts + 1 });
            return InvalidCode();
        }

        // Identity persists the account and removes its challenge together.
        user.EmailConfirmed = true;
        EnsureSaved(await users.RemoveAuthenticationTokenAsync(user, TokenProvider, TokenName));
        return Results.NoContent();
    }

    private static IResult InvalidCode() =>
        Results.Problem(statusCode: 400, title: "The verification code is invalid or expired. Request a new code if needed.");

    private static async Task<ApplicationUser> FindUser(ICurrentUser current, UserManager<ApplicationUser> users)
    {
        var user = await users.FindByIdAsync(current.UserId.ToString());
        if (user is null || user.IsDisabled || string.IsNullOrWhiteSpace(user.Email))
            throw new UnauthorizedAccessException();
        return user;
    }

    private static async Task<PendingCode?> FindCode(ApplicationUser user, UserManager<ApplicationUser> users)
    {
        var json = await users.GetAuthenticationTokenAsync(user, TokenProvider, TokenName);
        var pending = json is null ? null : JsonSerializer.Deserialize<PendingCode>(json);
        return string.Equals(pending?.Address, user.Email, StringComparison.OrdinalIgnoreCase) ? pending : null;
    }

    private static async Task StoreCode(ApplicationUser user, UserManager<ApplicationUser> users, PendingCode pending)
    {
        try
        {
            EnsureSaved(await users.SetAuthenticationTokenAsync(user, TokenProvider, TokenName, JsonSerializer.Serialize(pending)));
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new ConcurrencyConflictException("The verification request changed. Please try again.");
        }
    }

    private static void EnsureSaved(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new ConcurrencyConflictException("The verification request changed. Please try again.");
    }

    private sealed record PendingCode(Guid Id, string Address, string Hash, DateTimeOffset SentAt,
        DateTimeOffset ExpiresAt, int FailedAttempts);

    public sealed record EmailVerificationCode(string Code);
    public sealed record EmailVerificationDispatch(string Status, string Message, string MaskedEmail,
        int RetryAfterSeconds, DateTimeOffset ExpiresAt);
}
