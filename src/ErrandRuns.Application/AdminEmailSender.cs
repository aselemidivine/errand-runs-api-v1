namespace ErrandRuns.Application;

public interface IAdminEmailSender
{
    bool IsEnabled { get; }
    Task Send(IReadOnlyList<string> addresses, ErrandEmail email, CancellationToken ct);
}

public sealed record ErrandEmail(string Template, string Subject, string Heading, string Body,
    string? Detail = null, string? Note = null, string FirstName = "there", int? ExpiryMinutes = null, string? ActionUrl = null);

public static class ErrandEmailTemplates
{
    public static ErrandEmail Welcome(AccountDetails account)
    {
        var firstName = FriendlyName(account.DisplayName);
        var (template, subject, nextStep) = account.Role switch
        {
            "Runner" => ("welcome-runner", "Welcome to the ErrandRuns runner community",
                "Complete your runner profile and submit it for verification so you can start accepting errands."),
            "Vendor" => ("welcome-vendor", "Welcome to ErrandRuns for vendors",
                "Set up your storefront, add your products, and submit your business details for verification."),
            _ => ("welcome-customer", $"Welcome to ErrandRuns, {firstName}!",
                "Open ErrandRuns to request your first errand or shop from local vendors.")
        };
        return new(template, subject, $"Welcome, {firstName}!",
            $"We're glad you're here. Your ErrandRuns account is ready.\n\n{nextStep}", FirstName: firstName);
    }

    public static ErrandEmail OneTimeCode(string code, int validityMinutes, string? displayName = null) =>
        new("otp", "Your ErrandRuns verification code", "Verify your request",
            $"Enter this one-time code in ErrandRuns. It expires in {validityMinutes} minutes.", code,
            "Keep this code private. If you didn't request it, you can ignore this email.",
            FriendlyName(displayName), validityMinutes);

    public static ErrandEmail PasswordReset(string token, int validityMinutes, string? displayName) =>
        new("forgot-password", "Reset your ErrandRuns password", "Choose a new password",
            $"Copy the reset token below into the password reset screen in ErrandRuns. It expires in {validityMinutes} minutes.", token,
            "If you didn't request a password reset, you can ignore this email.", FriendlyName(displayName), validityMinutes);

    public static ErrandEmail VendorPasswordReset(string link, int validityMinutes, string? displayName) =>
        new("vendor-forgot-password", "Reset your ErrandRuns vendor password", "Choose a new password",
            $"Open the link below to reset your vendor password. It expires in {validityMinutes} minutes.",
            Note: "If you didn't request a password reset, you can ignore this email.",
            FirstName: FriendlyName(displayName), ExpiryMinutes: validityMinutes, ActionUrl: link);

    public static ErrandEmail PasswordChanged(string? displayName) =>
        new("password-changed", "Your ErrandRuns password has changed", "Password updated",
            "Your ErrandRuns password was changed. Use your new password the next time you sign in.",
            Note: "If you didn't make this change, reset your password and contact ErrandRuns support.",
            FirstName: FriendlyName(displayName));

    public static ErrandEmail ServiceAnnouncement(string subject, string body) =>
        new("service-announcement", subject, subject, body);

    private static string FriendlyName(string? displayName) =>
        displayName?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "there";
}
