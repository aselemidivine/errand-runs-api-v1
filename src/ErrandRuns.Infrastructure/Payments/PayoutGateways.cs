using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace ErrandRuns.Infrastructure.Payments;

public sealed class PaystackPayoutGateway(
    IHttpClientFactory clients,
    IOptions<PaystackOptions> options) : IPayoutGateway, IVendorTransferGateway
{
    public string? Environment => options.Value.SecretKey switch
    {
        var key when key.StartsWith("sk_live_", StringComparison.Ordinal) => "live",
        var key when key.StartsWith("sk_test_", StringComparison.Ordinal) => "test",
        _ => null
    };

    public async Task<string> SubmitVendor(string reference, Money amount, string recipientCode, CancellationToken ct)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync("/transfer", new
        {
            source = "balance", amount = checked((long)(amount.Amount * 100m)), currency = amount.Currency,
            recipient = recipientCode, reason = "ErrandRuns vendor withdrawal", reference
        }, ct);
        return VendorTransferStatus(await Read(response, ct), reference, amount);
    }

    public async Task<string?> VerifyVendor(string reference, Money amount, CancellationToken ct)
    {
        using var client = Client();
        using var response = await client.GetAsync($"/transfer/verify/{Uri.EscapeDataString(reference)}", ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        return VendorTransferStatus(await Read(response, ct), reference, amount);
    }

    private string VendorTransferStatus(JsonElement response, string reference, Money amount)
    {
        var data = response.GetProperty("data");
        if (OptionalString(data, "reference") != reference || OptionalString(data, "currency") != amount.Currency ||
            OptionalString(data, "domain") != Environment || !data.TryGetProperty("amount", out var value) ||
            !value.TryGetDecimal(out var subunits) || subunits != amount.Amount * 100m)
            throw new DomainException("The Paystack transfer details could not be verified.");
        return RequiredString(data, "status");
    }
    public async Task<IReadOnlyList<PayoutBank>> ListBanks(CancellationToken ct)
    {
        using var client = Client();
        var banks = new Dictionary<string, PayoutBank>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var path = "/bank?country=nigeria&currency=NGN&type=nuban&use_cursor=true&perPage=100";
            if (cursor is not null) path += "&next=" + Uri.EscapeDataString(cursor);
            using var response = await client.GetAsync(path, ct);
            var result = await Read(response, ct);
            foreach (var value in result.GetProperty("data").EnumerateArray())
            {
                if (!value.TryGetProperty("active", out var active) || !active.GetBoolean()) continue;
                var code = RequiredString(value, "code");
                banks[code] = new(RequiredString(value, "name"), code, OptionalString(value, "type") ?? "nuban",
                    OptionalString(value, "country") ?? "Nigeria", OptionalString(value, "currency") ?? "NGN");
            }
            cursor = result.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object
                ? OptionalString(meta, "next") : null;
            if (!string.IsNullOrEmpty(cursor) && !seen.Add(cursor))
                throw new DomainException("The bank provider returned a repeated page.");
        } while (!string.IsNullOrEmpty(cursor));
        return banks.Values.OrderBy(value => value.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<PayoutRecipient> CreateRecipient(
        string bankCode, string accountNumber, string name, CancellationToken ct)
    {
        var client = Client();
        using var resolve = await client.GetAsync(
            $"/bank/resolve?account_number={Uri.EscapeDataString(accountNumber)}&bank_code={Uri.EscapeDataString(bankCode)}", ct);
        var resolved = await Read(resolve, ct);
        var accountName = resolved.GetProperty("data").GetProperty("account_name").GetString()
            ?? throw new DomainException("Bank account could not be resolved.");

        using var response = await client.PostAsJsonAsync("/transferrecipient", new
        {
            type = "nuban",
            name = string.IsNullOrWhiteSpace(accountName) ? name : accountName,
            account_number = accountNumber,
            bank_code = bankCode,
            currency = "NGN"
        }, ct);
        var result = await Read(response, ct);
        var code = result.GetProperty("data").GetProperty("recipient_code").GetString()
            ?? throw new DomainException("Payout recipient could not be created.");
        return new(code, accountName, accountNumber[^4..]);
    }

    public async Task<PayoutSubmission> Submit(
        Guid payoutId, Money amount, string recipientCode, CancellationToken ct)
    {
        if (amount.Currency != "NGN") throw new DomainException("Paystack payouts currently require NGN.");
        using var response = await Client().PostAsJsonAsync("/transfer", new
        {
            source = "balance",
            amount = checked((long)(amount.Amount * 100m)),
            recipient = recipientCode,
            reason = "ErrandRuns runner earnings",
            reference = $"runner-payout-{payoutId:N}"
        }, ct);
        var result = await Read(response, ct);
        var reference = result.GetProperty("data").GetProperty("reference").GetString()
            ?? throw new DomainException("Payout reference was not returned.");
        return new(reference);
    }

    private HttpClient Client()
    {
        var client = clients.CreateClient("Paystack");
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", options.Value.SecretKey);
        return client;
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response, CancellationToken ct)
    {
        var value = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!response.IsSuccessStatusCode ||
            !value.TryGetProperty("status", out var status) || !status.GetBoolean())
        {
            var message = value.TryGetProperty("message", out var detail)
                ? detail.GetString() : "Payout provider request failed.";
            throw new DomainException(message ?? "Payout provider request failed.");
        }
        return value;
    }

    private static string RequiredString(JsonElement value, string property) =>
        OptionalString(value, property)
        ?? throw new DomainException($"Payout provider did not return bank {property}.");

    private static string? OptionalString(JsonElement value, string property) =>
        value.TryGetProperty(property, out var result) && result.ValueKind == JsonValueKind.String
            ? result.GetString()
            : null;
}

public sealed class DevelopmentPayoutGateway : IPayoutGateway, IVendorTransferGateway
{
    public string Environment => "development";
    public Task<string> SubmitVendor(string reference, Money amount, string recipientCode, CancellationToken ct) => Task.FromResult("success");
    public Task<string?> VerifyVendor(string reference, Money amount, CancellationToken ct) => Task.FromResult<string?>(null);
    private static readonly IReadOnlyList<PayoutBank> Banks =
    [
        new("Access Bank", "044", "nuban", "Nigeria", "NGN"),
        new("First Bank of Nigeria", "011", "nuban", "Nigeria", "NGN"),
        new("Guaranty Trust Bank", "058", "nuban", "Nigeria", "NGN"),
        new("United Bank for Africa", "033", "nuban", "Nigeria", "NGN"),
        new("Zenith Bank", "057", "nuban", "Nigeria", "NGN")
    ];

    public Task<IReadOnlyList<PayoutBank>> ListBanks(CancellationToken ct) => Task.FromResult(Banks);

    public Task<PayoutRecipient> CreateRecipient(string bankCode, string accountNumber, string name, CancellationToken ct) =>
        Task.FromResult(new PayoutRecipient("dev-recipient-" + Guid.NewGuid().ToString("N"), name.Trim(), accountNumber[^4..]));

    public Task<PayoutSubmission> Submit(Guid payoutId, Money amount, string recipientCode, CancellationToken ct) =>
        Task.FromResult(new PayoutSubmission("dev-transfer-" + payoutId.ToString("N")));
}

public sealed class UnavailablePayoutGateway : IPayoutGateway, IVendorTransferGateway
{
    public string? Environment => null;
    public Task<string> SubmitVendor(string reference, Money amount, string recipientCode, CancellationToken ct) =>
        throw new ExternalServiceException("Vendor transfers are not configured.", statusCode: 503);
    public Task<string?> VerifyVendor(string reference, Money amount, CancellationToken ct) =>
        throw new ExternalServiceException("Vendor transfers are not configured.", statusCode: 503);
    public Task<IReadOnlyList<PayoutBank>> ListBanks(CancellationToken ct) =>
        throw new DomainException("Payout provider is not configured.");
    public Task<PayoutRecipient> CreateRecipient(string bankCode, string accountNumber, string name, CancellationToken ct) =>
        throw new DomainException("Payout provider is not configured.");
    public Task<PayoutSubmission> Submit(Guid payoutId, Money amount, string recipientCode, CancellationToken ct) =>
        throw new DomainException("Payout provider is not configured.");
}
