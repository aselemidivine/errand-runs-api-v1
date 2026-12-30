using ErrandRuns.Application;

namespace ErrandRuns.Api;

internal sealed class AccountEmailNotifications(IAdminEmailSender sender, ILogger<AccountEmailNotifications> logger)
{
    public bool IsEnabled => sender.IsEnabled;

    public async Task Send(string address, ErrandEmail email, CancellationToken ct)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(address)) return;

        try
        {
            await sender.Send([address], email, ct);
        }
        catch (ExternalServiceException error)
        {
            logger.LogWarning("Account email delivery failed for template {EmailCategory} with status {StatusCode}.",
                email.Template, error.StatusCode);
        }
    }
}
