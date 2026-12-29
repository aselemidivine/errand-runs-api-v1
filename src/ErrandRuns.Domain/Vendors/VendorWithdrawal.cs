namespace ErrandRuns.Domain.Vendors;

public enum VendorWithdrawalStatus { Pending, Submitted, Paid, Failed, Reversed }

public sealed class VendorWithdrawal
{
    private VendorWithdrawal() { }

    public VendorWithdrawal(Guid id, Guid vendorId, decimal amount, string key, string environment,
        string recipientCode, DateTimeOffset now)
    {
        Id = id;
        VendorId = vendorId;
        Amount = amount;
        IdempotencyKey = key;
        Environment = environment;
        RecipientCode = recipientCode;
        Reference = $"vendor-payout-{id:N}";
        RequestedAt = UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid VendorId { get; private set; }
    public decimal Amount { get; private set; }
    public string IdempotencyKey { get; private set; } = "";
    public string Environment { get; private set; } = "";
    public string RecipientCode { get; private set; } = "";
    public string Reference { get; private set; } = "";
    public VendorWithdrawalStatus Status { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void Reconcile(string outcome, DateTimeOffset now)
    {
        var next = (Status, outcome) switch
        {
            (VendorWithdrawalStatus.Pending or VendorWithdrawalStatus.Submitted, "success") => VendorWithdrawalStatus.Paid,
            (VendorWithdrawalStatus.Pending or VendorWithdrawalStatus.Submitted, "failed") => VendorWithdrawalStatus.Failed,
            (VendorWithdrawalStatus.Pending or VendorWithdrawalStatus.Submitted or VendorWithdrawalStatus.Paid, "reversed") => VendorWithdrawalStatus.Reversed,
            (VendorWithdrawalStatus.Pending, "pending" or "received" or "processing" or "otp") => VendorWithdrawalStatus.Submitted,
            _ => Status
        };
        if (next == Status) return;
        Status = next;
        UpdatedAt = now;
    }
}
