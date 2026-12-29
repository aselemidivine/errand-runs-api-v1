using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Payments;
using ErrandRuns.Domain.Vendors;
using ErrandRuns.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

internal static class VendorFinanceEndpoints
{
    public static void Map(RouteGroupBuilder vendorDashboard)
    {
        vendorDashboard.MapGet("/payout-banks", (IPayoutGateway gateway, CancellationToken ct) => gateway.ListBanks(ct))
            .WithSummary("List supported Nigerian payout banks");

        vendorDashboard.MapGet("/payout-account", async (ICurrentUser current, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var vendor = await FindVendor(current, db, ct);
            var account = await db.VendorPayoutAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.VendorId == vendor.Id, ct);
            return account is null ? Results.NoContent() : Results.Ok(Describe(account));
        }).Produces<VendorBankDetails>().Produces(204);

        vendorDashboard.MapPut("/payout-account", async (VendorBankRequest request, ICurrentUser current, ErrandRunsDbContext db,
            IPayoutGateway gateway, IVendorTransferGateway transfers, IClock clock, CancellationToken ct) =>
        {
            var vendor = await FindVendor(current, db, ct);
            var number = request.AccountNumber?.Trim();
            if (number is not { Length: 10 } || !number.All(char.IsAsciiDigit))
                throw new ArgumentException("Enter a valid 10-digit Nigerian bank account number.", nameof(request.AccountNumber));
            var environment = transfers.Environment ?? throw new ExternalServiceException("Vendor transfers are not configured.", statusCode: 503);

            var bank = (await gateway.ListBanks(ct)).FirstOrDefault(x => x.Code == request.BankCode?.Trim())
                ?? throw new ArgumentException("Select a supported Nigerian bank.", nameof(request.BankCode));
            var recipient = await gateway.CreateRecipient(bank.Code, number, bank.Name, ct);
            var account = await db.VendorPayoutAccounts.SingleOrDefaultAsync(x => x.VendorId == vendor.Id, ct);
            if (account is null)
            {
                account = new VendorPayoutAccount(vendor.Id);
                db.VendorPayoutAccounts.Add(account);
            }
            account.Update(bank.Code, bank.Name, recipient.AccountName, recipient.AccountNumberLast4, recipient.RecipientCode, environment, clock.UtcNow);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 })
            { throw new DomainException("Bank details were saved by another request. Reload the account and try again."); }
            return Results.Ok(Describe(account));
        }).RequireRateLimiting("sensitive").Produces<VendorBankDetails>();

        vendorDashboard.MapGet("/wallet", async (int? page, int? pageSize, ICurrentUser current, ErrandRunsDbContext db,
            VendorWithdrawalService withdrawals, CancellationToken ct) =>
        {
            var vendor = await FindVendor(current, db, ct);
            var credits = db.VendorOrders.AsNoTracking()
                .Where(x => x.VendorId == vendor.Id && x.Currency == "NGN" && x.WalletCreditedAt != null);
            var number = Math.Max(1, page ?? 1);
            var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var skip = (int)Math.Min((long)(number - 1) * size, int.MaxValue);
            var total = await credits.CountAsync(ct);
            var totalCredited = await credits.SumAsync(x => x.Subtotal, ct);
            var balance = await withdrawals.AvailableBalance(vendor.Id, ct);
            var items = await credits.OrderByDescending(x => x.WalletCreditedAt).ThenByDescending(x => x.Id)
                .Skip(skip).Take(size)
                .Select(x => new VendorWalletCredit(x.Id, x.ErrandId, x.Subtotal + x.DeliveryFee, x.DeliveryFee,
                    x.Subtotal, x.Currency, x.WalletCreditedAt!.Value)).ToListAsync(ct);
            return Results.Ok(new VendorWallet(new MoneyDetails(balance, "NGN"), new MoneyDetails(totalCredited, "NGN"), items, number, size, total));
        }).Produces<VendorWallet>();

        vendorDashboard.MapPost("/wallet/credits/{orderId:guid}/verify", async (Guid orderId, ICurrentUser current,
            ErrandRunsDbContext db, IPaymentGateway payments, IVendorTransferGateway transfers, VendorWithdrawalService withdrawals,
            CancellationToken ct) =>
        {
            var vendor = await FindVendor(current, db, ct);
            var order = await db.VendorOrders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == orderId &&
                x.VendorId == vendor.Id && x.WalletCreditedAt != null, ct)
                ?? throw new KeyNotFoundException("Vendor wallet credit not found.");
            var payment = await db.Payments.Where(x => x.ErrandId == order.ErrandId && x.Status == PaymentStatus.Confirmed && x.Provider == "Paystack")
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct)
                ?? throw new DomainException("This credit has no confirmed Paystack payment to verify.");
            if (payment.ProviderEnvironment is null)
            {
                var mode = transfers.Environment;
                if (mode is not ("live" or "test")) throw new ExternalServiceException("Paystack is not configured.", statusCode: 503);
                var verified = await payments.Verify(payment.ProviderReference, payment.Amount, ct);
                if (!verified.Succeeded || verified.ProviderEnvironment != mode || verified.Reference != payment.ProviderReference ||
                    verified.Amount != order.Total || verified.Amount != payment.Amount.Amount || verified.Currency != order.Currency ||
                    verified.Currency != payment.Amount.Currency || payment.CustomerId != order.CustomerId)
                    throw new DomainException("The recorded order does not match a confirmed payment in the current Paystack environment.");
                payment.RecordVerifiedEnvironment(mode);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateConcurrencyException) { throw new ConcurrencyConflictException("The payment changed. Reload the wallet and retry."); }
            }
            return Results.Ok(new { AvailableBalance = new MoneyDetails(await withdrawals.AvailableBalance(vendor.Id, ct), "NGN") });
        }).RequireRateLimiting("sensitive");

        vendorDashboard.MapPost("/payouts", async (VendorWithdrawalRequest request, HttpContext http, ICurrentUser current,
            ErrandRunsDbContext db, VendorWithdrawalService withdrawals, CancellationToken ct) =>
        {
            var vendor = await FindVendor(current, db, ct);
            var result = await withdrawals.Withdraw(vendor, request.Amount, http.Request.Headers["Idempotency-Key"].ToString(), ct);
            return Results.Accepted($"/api/v1/vendors/me/payouts/{result.Id:D}", result);
        }).RequireRateLimiting("sensitive").Produces<VendorWithdrawalDetails>(202);

        vendorDashboard.MapGet("/payouts/{id:guid}", async (Guid id, ICurrentUser current, ErrandRunsDbContext db,
            VendorWithdrawalService withdrawals, CancellationToken ct) =>
        {
            var vendor = await FindVendor(current, db, ct);
            var entry = await withdrawals.History(vendor.Id).SingleOrDefaultAsync(x => x.Id == id, ct);
            return entry is null ? Results.NotFound() : Results.Ok(VendorWithdrawalService.Describe(entry));
        }).Produces<VendorWithdrawalDetails>();

        vendorDashboard.MapGet("/payouts", async (int? page, int? pageSize, ICurrentUser current, ErrandRunsDbContext db,
            VendorWithdrawalService withdrawals, CancellationToken ct) =>
        {
            var vendor = await FindVendor(current, db, ct);
            var query = withdrawals.History(vendor.Id);
            var number = Math.Max(1, page ?? 1);
            var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var skip = (int)Math.Min((long)(number - 1) * size, int.MaxValue);
            var total = await query.CountAsync(ct);
            var entries = await query.OrderByDescending(x => x.RequestedAt).ThenByDescending(x => x.Id)
                .Skip(skip).Take(size).ToListAsync(ct);
            return Results.Ok(new AdminPage<VendorWithdrawalDetails>(entries.Select(VendorWithdrawalService.Describe).ToArray(), number, size, total));
        }).Produces<AdminPage<VendorWithdrawalDetails>>();
    }

    private static async Task<Vendor> FindVendor(ICurrentUser current, ErrandRunsDbContext db, CancellationToken ct) =>
        await db.Vendors.AsNoTracking().SingleOrDefaultAsync(x => x.OwnerId == current.UserId, ct)
        ?? throw new KeyNotFoundException("Vendor profile not found.");

    private static VendorBankDetails Describe(VendorPayoutAccount account) =>
        new(account.BankCode, account.BankName, account.AccountName, $"******{account.AccountNumberLast4}", account.UpdatedAt);
}

public sealed record VendorBankRequest(string BankCode, string AccountNumber);
public sealed record VendorBankDetails(string BankCode, string BankName, string AccountName, string MaskedAccountNumber, DateTimeOffset UpdatedAt);
public sealed record VendorWalletCredit(Guid OrderId, Guid ErrandId, decimal GrossAmount, decimal ServiceFee, decimal NetAmount,
    string Currency, DateTimeOffset CreditedAt);
public sealed record VendorWithdrawalRequest(decimal Amount);
public sealed record VendorWallet(MoneyDetails AvailableBalance, MoneyDetails TotalCredited, IReadOnlyList<VendorWalletCredit> Transactions, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);
}
