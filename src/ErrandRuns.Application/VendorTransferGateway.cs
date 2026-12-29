using ErrandRuns.Domain.Common;

namespace ErrandRuns.Application;

public interface IVendorTransferGateway
{
    string? Environment { get; }
    Task<string> SubmitVendor(string reference, Money amount, string recipientCode, CancellationToken ct);
    Task<string?> VerifyVendor(string reference, Money amount, CancellationToken ct);
}
