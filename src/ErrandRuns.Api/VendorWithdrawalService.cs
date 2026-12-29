using System.Data;
using System.Text.Json;
using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Payments;
using ErrandRuns.Domain.Vendors;
using ErrandRuns.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

internal sealed class VendorWithdrawalService(ErrandRunsDbContext db, IVendorTransferGateway gateway, IClock clock)
{
    public IQueryable<VendorWithdrawal> History(Guid vendorId) => db.VendorWithdrawals.AsNoTracking().Where(x => x.VendorId == vendorId);

    public async Task<decimal> AvailableBalance(Guid vendorId, CancellationToken ct)
    {
        var environment = gateway.Environment;
        if (environment is null) return 0;
        var credited = await db.VendorOrders.Where(order => order.VendorId == vendorId && order.Currency == "NGN" && order.WalletCreditedAt != null &&
            db.Payments.Any(payment => payment.ErrandId == order.ErrandId && payment.Status == PaymentStatus.Confirmed &&
                (payment.ProviderEnvironment == environment || (environment == "development" && payment.ProviderEnvironment == null && payment.Provider == "Development"))))
            .SumAsync(x => x.Subtotal, ct);
        var reserved = await History(vendorId).Where(x => x.Environment == environment &&
            (x.Status == VendorWithdrawalStatus.Pending || x.Status == VendorWithdrawalStatus.Submitted || x.Status == VendorWithdrawalStatus.Paid))
            .SumAsync(x => x.Amount, ct);
        return Math.Max(0m, credited - reserved);
    }

    public async Task<VendorWithdrawalDetails> Withdraw(Vendor vendor, decimal amount, string key, CancellationToken ct)
    {
        if (amount <= 0 || amount > 9999999999999999.99m || decimal.Round(amount, 2) != amount)
            throw new ArgumentException("Enter a positive NGN amount with at most two decimal places.", nameof(amount));
        key = key.Trim();
        if (key.Length is < 8 or > 120) throw new ArgumentException("Idempotency-Key must contain 8 to 120 characters.");
        var environment = gateway.Environment ?? throw new ExternalServiceException("Vendor transfers are not configured.", statusCode: 503);
        if (environment != "development" && !db.Database.IsRelational())
            throw new ExternalServiceException("Paystack withdrawals require a persistent wallet database.", statusCode: 503);
        var withdrawal = await Reserve(vendor, amount, key, environment, ct);
        if (withdrawal.Status is not (VendorWithdrawalStatus.Pending or VendorWithdrawalStatus.Submitted)) return Describe(withdrawal);

        var money = new Money(withdrawal.Amount, "NGN");
        string? outcome = null;
        try
        {
            outcome = withdrawal.Status == VendorWithdrawalStatus.Pending
                ? await gateway.SubmitVendor(withdrawal.Reference, money, withdrawal.RecipientCode, ct)
                : await gateway.VerifyVendor(withdrawal.Reference, money, ct);
        }
        catch (Exception error) when (IsProviderError(error, ct))
        {
            // A duplicate reference or timeout can occur after the provider accepted the transfer.
            if (withdrawal.Status == VendorWithdrawalStatus.Pending)
            {
                try { outcome = await gateway.VerifyVendor(withdrawal.Reference, money, ct); }
                catch (Exception verifyError) when (IsProviderError(verifyError, ct)) { }
            }
        }
        if (outcome is not null) await SaveOutcome(withdrawal, outcome, ct);
        return Describe(withdrawal);
    }

    private static bool IsProviderError(Exception error, CancellationToken ct) =>
        error is DomainException or ExternalServiceException or HttpRequestException or JsonException ||
        (error is OperationCanceledException && !ct.IsCancellationRequested);

    private async Task<VendorWithdrawal> Reserve(Vendor vendor, decimal amount, string key,
        string environment, CancellationToken ct)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        try
        {
            var existing = await db.VendorWithdrawals.SingleOrDefaultAsync(x => x.VendorId == vendor.Id && x.IdempotencyKey == key, ct);
            if (existing is not null)
            {
                if (existing.Amount != amount || existing.Environment != environment)
                    throw new DomainException("This Idempotency-Key was used for a different vendor withdrawal.");
                return existing;
            }

            if (!await db.Vendors.AnyAsync(x => x.Id == vendor.Id && x.IsApproved, ct))
                throw new DomainException("Complete vendor verification before withdrawing funds.");
            var account = await db.VendorPayoutAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.VendorId == vendor.Id, ct)
                ?? throw new DomainException("Save a verified payout account first.");
            if (account.Environment != environment)
                throw new DomainException("Verify your payout account in the current payment environment first.");
            if (await AvailableBalance(vendor.Id, ct) < amount)
                throw new DomainException("Insufficient withdrawable balance.");

            var withdrawal = new VendorWithdrawal(Guid.NewGuid(), vendor.Id, amount, key, environment, account.RecipientCode, clock.UtcNow);
            db.VendorWithdrawals.Add(withdrawal);
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return withdrawal;
        }
        catch (Exception error) when (error is SqlException { Number: 1205 or 2601 or 2627 } ||
            error is DbUpdateException { InnerException: SqlException { Number: 1205 or 2601 or 2627 } })
        {
            throw new ConcurrencyConflictException("The wallet changed. Retry this withdrawal with the same Idempotency-Key.");
        }
    }

    public async Task ReconcileWebhook(string reference, string outcome, string? environment, decimal amount, string? currency, CancellationToken ct)
    {
        if (currency != "NGN" || environment is not ("live" or "test")) return;
        var withdrawal = await db.VendorWithdrawals.SingleOrDefaultAsync(x => x.Reference == reference &&
            x.Environment == environment && x.Amount == amount, ct);
        if (withdrawal is not null) await SaveOutcome(withdrawal, outcome, ct);
    }

    private async Task SaveOutcome(VendorWithdrawal withdrawal, string outcome, CancellationToken ct)
    {
        withdrawal.Reconcile(outcome, clock.UtcNow);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            await db.Entry(withdrawal).ReloadAsync(ct);
            withdrawal.Reconcile(outcome, clock.UtcNow);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException)
            { throw new ConcurrencyConflictException("The withdrawal status was updated concurrently."); }
        }
    }

    public static VendorWithdrawalDetails Describe(VendorWithdrawal x) =>
        new(x.Id, x.Amount, "NGN", x.Status, x.Reference, x.Environment, x.RequestedAt, x.UpdatedAt);
}

public sealed record VendorWithdrawalDetails(Guid Id, decimal Amount, string Currency, VendorWithdrawalStatus Status,
    string Reference, string Environment, DateTimeOffset RequestedAt, DateTimeOffset UpdatedAt);
