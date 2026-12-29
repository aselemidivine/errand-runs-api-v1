using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Communications;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Payments;

namespace ErrandRuns.Application;

public sealed class CustomerPaymentService(
    IPaymentRepository payments,
    IErrandRepository errands,
    IRunnerRepository runners,
    IPaymentGateway gateway,
    IAuthenticationService accounts,
    INotificationPublisher notifications,
    ICurrentUser current,
    IClock clock,
    IVendorMarketplaceRepository? marketplace = null)
{
    public async Task<ErrandPaymentDetails> Initialize(
        Guid errandId,
        InitializeErrandPayment request,
        string? idempotencyKey,
        CancellationToken ct)
    {
        EnsureCustomer();
        var errand = await OwnedErrand(errandId, ct);
        return await InitializePayment(errand, request, idempotencyKey, false, ct);
    }

    public async Task<ErrandPaymentDetails> InitializeForAdmin(Guid errandId, InitializeErrandPayment request,
        string? idempotencyKey, CancellationToken ct) =>
        await InitializePayment(await FindErrand(errandId, ct), request, idempotencyKey, true, ct);

    private async Task<ErrandPaymentDetails> InitializePayment(Errand errand, InitializeErrandPayment request,
        string? idempotencyKey, bool reserveForAdmin, CancellationToken ct)
    {
        if (errand.Status != ErrandStatus.PendingPayment)
            throw new DomainException("Only an errand awaiting payment can be paid.");

        var method = NormalizeMethod(request.PaymentMethod);
        var key = NormalizeIdempotencyKey(idempotencyKey);
        var payment = await payments.FindByIdempotencyKey(key, ct);
        if (payment is not null &&
            (payment.CustomerId != errand.CustomerId || payment.ErrandId != errand.Id))
            throw new DomainException("Idempotency-Key has already been used for another payment.");

        payment ??= await payments.FindCurrentForErrand(errand.Id, ct);
        if (reserveForAdmin && !errand.RequiresManualAssignment)
        {
            errand.RequireManualAssignment();
            await payments.Save(ct);
        }
        if (payment is null)
        {
            payment = new Payment(
                Guid.NewGuid(),
                errand.Id,
                errand.CustomerId,
                new Money(errand.TotalEstimate, errand.Currency),
                key,
                clock.UtcNow);
            await payments.Add(payment, ct);
            await payments.Save(ct);
        }

        if (payment.Status != PaymentStatus.Pending ||
            !string.IsNullOrWhiteSpace(payment.ProviderReference))
            return Map(payment);

        var account = await accounts.GetAccount(errand.CustomerId, ct)
            ?? throw new KeyNotFoundException("Customer account was not found.");
        var intent = await gateway.CreateIntent(
            payment.Id,
            errand.Id,
            payment.Amount,
            account.Email,
            method,
            ct);
        payment.SetProviderIntent(
            intent.Provider,
            method,
            intent.Reference,
            intent.CheckoutUrl,
            intent.AccessCode,
            clock.UtcNow);
        await payments.Save(ct);
        await notifications.Publish(errand.CustomerId, NotificationType.Payment,
            "Checkout started", "Complete the payment to begin runner matching.", errand.Id, ct);
        return Map(payment, intent.DevelopmentMode);
    }

    public async Task<ErrandPaymentDetails> Get(
        Guid errandId,
        Guid paymentId,
        CancellationToken ct)
    {
        EnsureCustomer();
        await OwnedErrand(errandId, ct);
        var payment = await OwnedPayment(errandId, paymentId, ct);
        return Map(payment);
    }

    public async Task<ErrandPaymentDetails> GetCurrent(Guid errandId, CancellationToken ct)
    {
        EnsureCustomer();
        await OwnedErrand(errandId, ct);
        var payment = await payments.FindCurrentForErrand(errandId, ct)
            ?? throw new KeyNotFoundException("Payment not found.");
        if (payment.CustomerId != current.UserId) throw new UnauthorizedAccessException();
        return Map(payment);
    }

    public async Task<ErrandPaymentDetails> Verify(
        Guid errandId,
        Guid paymentId,
        CancellationToken ct)
    {
        EnsureCustomer();
        var errand = await OwnedErrand(errandId, ct);
        var payment = await OwnedPayment(errandId, paymentId, ct);
        await VerifyAndApply(payment, errand, ct);
        return Map(payment);
    }

    public async Task ReconcileSuccessfulCharge(string providerReference, CancellationToken ct)
    {
        var payment = await payments.FindByReference(providerReference, ct);
        if (payment is null || payment.Status == PaymentStatus.Confirmed) return;
        var errand = await errands.Find(payment.ErrandId, ct);
        if (errand is null) return;
        await VerifyAndApply(payment, errand, ct);
    }

    public async Task<ErrandPaymentDetails> VerifyForAdmin(Guid errandId, Guid paymentId, CancellationToken ct)
    {
        var errand = await FindErrand(errandId, ct);
        var payment = await FindPayment(errandId, paymentId, errand.CustomerId, ct);
        await VerifyAndApply(payment, errand, ct);
        return Map(payment);
    }

    public async Task<ErrandPaymentDetails> GetCurrentForAdmin(Guid errandId, CancellationToken ct)
    {
        var errand = await FindErrand(errandId, ct);
        var payment = await payments.FindCurrentForErrand(errandId, ct) ?? throw new KeyNotFoundException("Payment not found.");
        if (payment.CustomerId != errand.CustomerId) throw new UnauthorizedAccessException();
        return Map(payment);
    }
    public async Task<PaymentCallbackResult> ReconcileCallback(string providerReference,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(providerReference)||providerReference.Length>160)throw new ArgumentException("A valid payment reference is required.");
        var payment=await payments.FindByReference(providerReference,ct)??throw new KeyNotFoundException("Payment not found.");
        var errand=await errands.Find(payment.ErrandId,ct)??throw new KeyNotFoundException("Errand not found.");
        await VerifyAndApply(payment,errand,ct);
        return new(payment.Id,payment.ErrandId,payment.Status,payment.ProviderReference);
    }

    private async Task VerifyAndApply(Payment payment, Errand errand, CancellationToken ct)
    {
        if (payment.Status == PaymentStatus.Confirmed) return;
        if (string.IsNullOrWhiteSpace(payment.ProviderReference))
            throw new DomainException("Payment has not been initialized with the provider.");

        var result = await gateway.Verify(payment.ProviderReference, payment.Amount, ct);
        if (!string.Equals(result.Reference, payment.ProviderReference, StringComparison.Ordinal) ||
            result.Amount != payment.Amount.Amount ||
            !string.Equals(result.Currency, payment.Amount.Currency, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("The provider payment does not match this errand's amount or currency.");

        if (result.Succeeded)
        {
            payment.Confirm(result.Reference, clock.UtcNow, result.ProviderEnvironment);
            if (errand.Status == ErrandStatus.PendingPayment) errand.ConfirmPayment();
            else if (errand.Status != ErrandStatus.PaymentConfirmed)
                throw new DomainException("The errand can no longer accept this payment.");
            await payments.Save(ct);
            await notifications.Publish(
                payment.CustomerId,
                NotificationType.Payment,
                "Payment confirmed",
                "Your errand payment was confirmed and runner matching can begin.",
                payment.ErrandId,
                ct);
            var vendorOwnerId = marketplace is null
                ? null
                : await marketplace.FindVendorOwnerForErrand(payment.ErrandId, ct);
            if (vendorOwnerId is Guid vendorId)
                await notifications.Publish(vendorId,NotificationType.Payment,
                    "Marketplace order paid","Customer payment was confirmed. You can begin preparing the order.",
                    payment.ErrandId,ct);
            if (!errand.RequiresManualAssignment) await NotifyNearbyRunners(errand, ct);
        }
        else if (result.IsFinalFailure)
        {
            payment.MarkFailed(clock.UtcNow);
            await payments.Save(ct);
            await notifications.Publish(payment.CustomerId, NotificationType.Payment,
                "Payment not completed", "The payment was not completed. Try another payment method.",
                payment.ErrandId, ct);
        }
    }

    private async Task NotifyNearbyRunners(Errand errand, CancellationToken ct)
    {
        if (errand.Stops.Count == 0) return;
        const decimal radiusKm = 25m;
        var first = errand.Stops.OrderBy(stop => stop.Sequence).First().Location;
        var latitudeDelta = radiusKm / 111.32m;
        var longitudeScale = Math.Max(0.01m,
            (decimal)Math.Cos((double)first.Latitude * Math.PI / 180d));
        var longitudeDelta = radiusKm / (111.32m * longitudeScale);
        var candidates = await runners.SearchNearby(first.Latitude - latitudeDelta,
            first.Latitude + latitudeDelta, first.Longitude - longitudeDelta,
            first.Longitude + longitudeDelta, clock.UtcNow - TimeSpan.FromMinutes(5), 500, ct);
        var recipients = candidates.Where(runner => RunnerOfferService.Distance(
                first.Latitude, first.Longitude, runner.Latitude, runner.Longitude) <= radiusKm)
            .Select(runner => runner.RunnerId);
        await notifications.PublishMany(recipients, NotificationType.NewAssignment,
            "New errand near you",
            $"{errand.Title} is available nearby. Review the route and earnings before accepting.",
            errand.Id, ct);
    }

    private async Task<Errand> OwnedErrand(Guid id, CancellationToken ct)
    {
        var errand = await FindErrand(id, ct);
        if (errand.CustomerId != current.UserId) throw new UnauthorizedAccessException();
        return errand;
    }

    private async Task<Errand> FindErrand(Guid id, CancellationToken ct) =>
        await errands.Find(id, ct) ?? throw new KeyNotFoundException("Errand not found.");

    private Task<Payment> OwnedPayment(Guid errandId, Guid paymentId, CancellationToken ct) =>
        FindPayment(errandId, paymentId, current.UserId, ct);

    private async Task<Payment> FindPayment(Guid errandId, Guid paymentId, Guid customerId, CancellationToken ct)
    {
        var payment = await payments.Find(paymentId, ct)
            ?? throw new KeyNotFoundException("Payment not found.");
        if (payment.CustomerId != customerId || payment.ErrandId != errandId)
            throw new UnauthorizedAccessException();
        return payment;
    }

    private void EnsureCustomer()
    {
        if (!current.IsInRole("Customer")) throw new UnauthorizedAccessException();
    }

    private static string NormalizeMethod(string? value) =>
        value?.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_') switch
        {
            "card" or "debit_card" or "credit_card" => "card",
            "bank" or "bank_transfer" => "bank_transfer",
            "ussd" => "ussd",
            _ => throw new DomainException("Payment method must be card, bank_transfer, or ussd.")
        };

    private static string NormalizeIdempotencyKey(string? value)
    {
        var key = value?.Trim() ?? string.Empty;
        if (key.Length is < 8 or > 120)
            throw new DomainException("Idempotency-Key header must contain 8 to 120 characters.");
        return key;
    }

    private static ErrandPaymentDetails Map(Payment payment, bool? developmentMode = null)
    {
        var reference = string.IsNullOrWhiteSpace(payment.ProviderReference)
            ? null
            : payment.ProviderReference;
        return new(
            payment.Id,
            payment.ErrandId,
            payment.Status,
            payment.Provider,
            payment.PaymentMethod,
            reference,
            payment.CheckoutUrl,
            payment.CheckoutUrl,
            payment.AccessCode,
            new MoneyDetails(payment.Amount.Amount, payment.Amount.Currency),
            developmentMode ?? payment.Provider.Equals("Development", StringComparison.OrdinalIgnoreCase),
            payment.CreatedAt,
            payment.UpdatedAt);
    }
}
public sealed record PaymentCallbackResult(Guid PaymentId,Guid ErrandId,PaymentStatus Status,string ProviderReference);
