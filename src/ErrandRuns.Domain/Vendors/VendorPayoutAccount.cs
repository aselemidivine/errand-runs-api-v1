namespace ErrandRuns.Domain.Vendors;

public sealed class VendorPayoutAccount
{
    private VendorPayoutAccount() { }
    public VendorPayoutAccount(Guid vendorId) => VendorId = vendorId;

    public Guid VendorId { get; private set; }
    public string BankCode { get; private set; } = "";
    public string BankName { get; private set; } = "";
    public string AccountName { get; private set; } = "";
    public string AccountNumberLast4 { get; private set; } = "";
    public string RecipientCode { get; private set; } = "";
    public string? Environment { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void Update(string bankCode, string bankName, string accountName, string last4, string recipientCode, string environment, DateTimeOffset now)
    {
        BankCode = bankCode;
        BankName = bankName;
        AccountName = accountName;
        AccountNumberLast4 = last4;
        RecipientCode = recipientCode;
        Environment = environment;
        UpdatedAt = now;
    }
}
