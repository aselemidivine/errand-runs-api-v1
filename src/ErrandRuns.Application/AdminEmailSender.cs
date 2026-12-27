namespace ErrandRuns.Application;

public interface IAdminEmailSender
{
    bool IsEnabled { get; }
    Task Send(IReadOnlyList<string> addresses, string subject, string body, CancellationToken ct);
}
