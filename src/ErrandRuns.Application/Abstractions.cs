using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Communications;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Payments;
using ErrandRuns.Domain.Runners;
using ErrandRuns.Domain.Users;
using ErrandRuns.Domain.Vendors;
using System.Text.Json.Serialization;
namespace ErrandRuns.Application;

public interface IErrandRepository
{
    Task Add(Errand value, CancellationToken ct);
    Task<Errand?> Find(Guid id, CancellationToken ct);
    Task<IReadOnlyList<Errand>> ListForUser(Guid userId, bool runner, bool? active, int skip, int take, CancellationToken ct);
    Task<int> CountForUser(Guid userId, bool runner, bool? active, CancellationToken ct);
    Task<IReadOnlyList<Errand>> PendingAssignments(Guid runnerId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Errand>>([]);
    Task<ErrandStatus?> StatusBeforeDispute(Guid errandId, CancellationToken ct) => Task.FromResult<ErrandStatus?>(null);
    Task<IReadOnlyList<Errand>> SearchForCustomer(Guid customerId, string query, int skip, int take, CancellationToken ct);
    Task<int> CountSearchForCustomer(Guid customerId, string query, CancellationToken ct);
    Task<IReadOnlyList<Errand>> ListAvailableOffers(int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Errand>>([]);
    Task<IReadOnlyList<Errand>> ListAvailableOffers(decimal minLatitude,
        decimal maxLatitude, decimal minLongitude, decimal maxLongitude,
        int take, CancellationToken ct) => ListAvailableOffers(take, ct);
    async Task<IReadOnlyList<Errand>> ListOffersForRunner(Guid runnerId, decimal minLatitude, decimal maxLatitude,
        decimal minLongitude, decimal maxLongitude, ErrandCategory? category, int take, CancellationToken ct) =>
        (await ListAvailableOffers(minLatitude, maxLatitude, minLongitude, maxLongitude, take, ct))
            .Concat(await PendingAssignments(runnerId, ct)).DistinctBy(x => x.Id).ToArray();
    void Remove(Errand value);
    Task Save(CancellationToken ct);
}
public interface IRunnerRepository
{
    Task<RunnerProfile?> Find(Guid id, CancellationToken ct);
    Task<IReadOnlyList<RunnerProfile>> Available(CancellationToken ct);
    async Task<IReadOnlyList<RunnerProfile>> AvailableForErrand(Guid errandId, CancellationToken ct)
    {
        var eligible = new List<RunnerProfile>();
        foreach (var runner in await Available(ct))
            if (!await HasDeclinedOffer(runner.UserId, errandId, ct)) eligible.Add(runner);
        return eligible;
    }
    Task<T> InAssignmentTransaction<T>(Func<Task<T>> work, CancellationToken ct) => work();
    async Task<RunnerProfile?> FindEligibleForErrand(Guid errandId, Guid runnerId, CancellationToken ct) =>
        (await AvailableForErrand(errandId, ct)).FirstOrDefault(x => x.UserId == runnerId);
    async Task<IReadOnlyList<RunnerProfile>> ListEligibleForErrand(Guid errandId, int skip, int take, CancellationToken ct) =>
        (await AvailableForErrand(errandId, ct)).Skip(skip).Take(take).ToArray();
    async Task<int> CountEligibleForErrand(Guid errandId, CancellationToken ct) => (await AvailableForErrand(errandId, ct)).Count;
    Task<IReadOnlyList<NearbyRunnerCandidate>> SearchNearby(decimal minLatitude,
        decimal maxLatitude, decimal minLongitude, decimal maxLongitude,
        DateTimeOffset locationFreshAfter, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<NearbyRunnerCandidate>>([]);
    Task<IReadOnlySet<Guid>> DeclinedOfferIds(Guid runnerId, CancellationToken ct) =>
        Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
    Task<bool> HasDeclinedOffer(Guid runnerId, Guid errandId, CancellationToken ct) =>
        Task.FromResult(false);
    void AddDeclinedOffer(RunnerDeclinedOffer decline) { }
    Task Save(CancellationToken ct);
}
public interface IRunnerVerificationRepository
{
    Task<RunnerVerification?> Find(Guid runnerId, CancellationToken ct);
    Task<IReadOnlyList<RunnerVerification>> Pending(int skip, int take, CancellationToken ct);
    Task<int> CountPending(CancellationToken ct);
    void Add(RunnerVerification verification);
    Task Save(CancellationToken ct);
}
public interface IPrivateDocumentStorage
{
    Task<string> Save(Guid ownerId, string purpose, DocumentUpload document, CancellationToken ct);
    Task Delete(string objectKey, CancellationToken ct);
    Task<DocumentUpload?> Read(string objectKey, CancellationToken ct);
}
public interface IRunnerFinanceRepository
{
    Task<RunnerPayoutAccount?> GetPayoutAccount(Guid runnerId, CancellationToken ct);
    void AddPayoutAccount(RunnerPayoutAccount account);
    Task<bool> HasEarning(Guid errandId, CancellationToken ct);
    void AddLedgerEntry(RunnerLedgerEntry entry);
    Task<decimal> Balance(Guid runnerId, string currency, CancellationToken ct);
    Task<IReadOnlyList<RunnerLedgerEntry>> ListLedger(Guid runnerId, int skip, int take, CancellationToken ct);
    Task<int> CountLedger(Guid runnerId, CancellationToken ct);
    Task<RunnerPayout?> FindPayout(Guid runnerId, string idempotencyKey, CancellationToken ct);
    Task<RunnerPayout?> FindPayoutByReference(string providerReference, CancellationToken ct);
    Task<bool> HasLedgerEntry(Guid payoutId, RunnerLedgerEntryType type, CancellationToken ct);
    void AddPayout(RunnerPayout payout);
    Task Save(CancellationToken ct);
}
public interface IPaymentRepository
{
    Task<Payment?> Find(Guid paymentId, CancellationToken ct);
    Task<Payment?> FindByReference(string providerReference, CancellationToken ct);
    Task<Payment?> FindByIdempotencyKey(string idempotencyKey, CancellationToken ct);
    Task<Payment?> FindCurrentForErrand(Guid errandId, CancellationToken ct);
    Task Add(Payment payment, CancellationToken ct);
    Task Save(CancellationToken ct);
}
public interface IPricingService { Money Estimate(int stopCount, decimal membershipDiscountPercent); PricingQuote Quote(PricingRequest request); }
public interface IRunnerMatchingService { Task<Guid?> FindRunner(Errand errand, CancellationToken ct); }
public interface IPaymentGateway
{
    Task<PaymentIntent> CreateIntent(
        Guid paymentId,
        Guid errandId,
        Money amount,
        string customerEmail,
        string paymentMethod,
        CancellationToken ct);
    Task<PaymentVerification> Verify(
        string providerReference,
        Money expectedAmount,
        CancellationToken ct);
}
public interface IPayoutGateway
{
    Task<IReadOnlyList<PayoutBank>> ListBanks(CancellationToken ct);
    Task<PayoutRecipient> CreateRecipient(string bankCode, string accountNumber, string name, CancellationToken ct);
    Task<PayoutSubmission> Submit(Guid payoutId, Money amount, string recipientCode, CancellationToken ct);
}
public interface ICurrentUser { Guid UserId { get; } bool IsInRole(string role); }
public interface IClock { DateTimeOffset UtcNow { get; } }
public interface ICompletionCodeProtector
{
    CompletionCodeChallenge Generate(Guid errandId);
    bool Verify(Guid errandId, string code, string hash);
}
public interface IPhoneOtpSender
{
    Task Send(string phoneNumber, string code, CancellationToken ct);
}

// Authentication contracts live in the application layer so the API does not
// depend directly on the chosen identity provider or persistence technology.
public sealed record RegisterAccount(string DisplayName, string Email, string Password, string? PhoneNumber = null);
public sealed record Login(string? EmailOrPhone, string Password, string? Email = null,string? TwoFactorMethod=null);
public sealed record GoogleSignIn(string IdToken, string Role);
public sealed record VerifiedGoogleIdentity(string Subject, string Email, string DisplayName);
public sealed record ChangePassword(string CurrentPassword, string NewPassword);
public sealed record DeleteAccountRequest(string CurrentPassword);
public sealed record UpdateAccount(string DisplayName, string? PhoneNumber, string? Bio);
public sealed record ForgotPassword(string Email);
public sealed record ResetPassword(string Email, string Token, string NewPassword);
public sealed record PasswordResetTicket(string Token, [property: JsonIgnore] string Email, [property: JsonIgnore] string? DisplayName);
public sealed record PhoneVerificationChallengeDetails(
    Guid ChallengeId,
    string MaskedPhoneNumber,
    DateTimeOffset ExpiresAt,
    int RetryAfterSeconds,
    string? DevelopmentCode = null);
public sealed record VerifyPhoneNumber(Guid ChallengeId, string Code);
public sealed record AccountDetails(
    Guid Id,
    string DisplayName,
    string Email,
    string? PhoneNumber,
    bool EmailConfirmed,
    bool PhoneNumberConfirmed,
    string? Bio,
    string Role,
    RunnerStatus? RunnerStatus,
    string? ProfilePictureUrl,
    DateTimeOffset? ProfilePictureUpdatedAt,
    decimal Rating=0,
    int ReviewCount=0,
    bool IsDisabled=false);
public sealed record ProfilePictureUpload(byte[] Data, string ContentType);
public sealed record ProfilePictureContent(byte[] Data, string ContentType, DateTimeOffset UpdatedAt);
public sealed record AuthenticationResult(AccountDetails? Account, IReadOnlyDictionary<string, string[]> Errors)
{
    public bool AccountCreated { get; init; }
    public bool Succeeded => Account is not null && Errors.Count == 0;
    public static AuthenticationResult Success(AccountDetails account) => new(account, new Dictionary<string, string[]>());
    public static AuthenticationResult Failure(params string[] errors) => new(null, new Dictionary<string, string[]> { ["auth"] = errors });
}
public interface IAuthenticationService
{
    Task<AuthenticationResult> RegisterCustomer(RegisterAccount request, CancellationToken ct);
    Task<AuthenticationResult> RegisterRunner(RegisterAccount request, CancellationToken ct);
    Task<AuthenticationResult> RegisterVendor(RegisterAccount request, CancellationToken ct);
    Task<AuthenticationResult> ValidateCredentials(Login request, CancellationToken ct);
    Task<AuthenticationResult> AuthenticateGoogle(VerifiedGoogleIdentity identity, string role, CancellationToken ct);
    Task<AuthenticationResult> ChangePassword(Guid userId, ChangePassword request, CancellationToken ct);
    Task DeleteAccount(Guid userId, DeleteAccountRequest request, CancellationToken ct);
    Task<AccountDetails?> GetAccount(Guid userId, CancellationToken ct);
    Task<AuthenticationResult> UpdateAccount(Guid userId, UpdateAccount request, CancellationToken ct);
    Task<AuthenticationResult> UpdateAccountProfile(
        Guid userId, UpdateAccount request, ProfilePictureUpload? profilePicture, CancellationToken ct);
    Task<ProfilePictureContent?> GetProfilePicture(Guid userId, CancellationToken ct);
    Task<AuthenticationResult> RemoveProfilePicture(Guid userId, CancellationToken ct);
    Task<PasswordResetTicket?> CreatePasswordReset(ForgotPassword request, CancellationToken ct);
    Task<AuthenticationResult> ResetPassword(ResetPassword request, CancellationToken ct);
    Task<PhoneVerificationChallengeDetails> RequestPhoneVerification(Guid userId, bool includeDevelopmentCode, CancellationToken ct);
    Task<AuthenticationResult> VerifyPhoneNumber(Guid userId, VerifyPhoneNumber request, CancellationToken ct);
}
public interface IGoogleIdentityVerifier
{
    Task<VerifiedGoogleIdentity?> Verify(string idToken, CancellationToken ct);
}
public sealed record InitializeErrandPayment(string PaymentMethod = "card");
public sealed record PaymentIntent(
    string Provider,
    string Reference,
    string? CheckoutUrl,
    string? AccessCode,
    bool DevelopmentMode = false);
public sealed record PaymentVerification(
    string Reference,
    string Status,
    decimal Amount,
    string Currency,
    string? ProviderEnvironment = null)
{
    public bool Succeeded => Status.Equals("success", StringComparison.OrdinalIgnoreCase);
    public bool IsFinalFailure => Status is "failed" or "abandoned" or "reversed";
}
public sealed record ErrandPaymentDetails(
    Guid Id,
    Guid ErrandId,
    PaymentStatus Status,
    string Provider,
    string PaymentMethod,
    string? Reference,
    string? AuthorizationUrl,
    string? CheckoutUrl,
    string? AccessCode,
    MoneyDetails Amount,
    bool DevelopmentMode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
public sealed record CreateStop(int Sequence, StopType Type, string Address, decimal Latitude, decimal Longitude, string? Instructions);
public sealed record CreateErrandItem(string Name, int Quantity, string? Unit = null, decimal? EstimatedUnitPrice = null);
public sealed record CreateErrand(
    string Title,
    ErrandCategory Category,
    DateTimeOffset? ScheduledFor,
    IReadOnlyList<CreateStop> Stops,
    decimal MerchandiseEstimate = 0,
    string Currency = "NGN",
    string? PreferredProvider = null,
    string? SpecialInstructions = null,
    IReadOnlyList<CreateErrandItem>? Items = null,
    decimal PackageWeightKg=0,
    PackageKind PackageKind=PackageKind.None);
public sealed record PricingPoint(decimal Latitude,decimal Longitude);
public sealed record PricingRequest(ErrandCategory Category,IReadOnlyList<PricingPoint> Route,decimal PackageWeightKg,PackageKind PackageKind,DateTimeOffset ServiceTime,decimal MembershipDiscountPercent=0,decimal SurgeMultiplier=1);
public sealed record PricingBreakdown(decimal BaseFee,decimal DistanceKm,decimal DistanceFee,decimal StopFee,decimal WeightFee,decimal HandlingFee,decimal CategoryMultiplier,decimal TrafficMultiplier,decimal SurgeMultiplier,decimal Discount,decimal Total,string Currency);
public sealed record PricingQuote(Money Fee,PricingBreakdown Breakdown);
public sealed record MoneyDetails(decimal Amount, string Currency);
public sealed record ErrandSummary(Guid Id, string Title, ErrandCategory Category, ErrandStatus Status, int StopCount, Guid? RunnerId, MoneyDetails TotalEstimate, DateTimeOffset CreatedAt);
public sealed record ErrandStopDetails(Guid Id, int Sequence, StopType Type, string Address, decimal Latitude, decimal Longitude, string? Instructions, StopStatus Status, DateTimeOffset? CompletedAt);
public sealed record ErrandItemDetails(Guid Id, string Name, int Quantity, string Unit, decimal? EstimatedUnitPrice);
public sealed record ErrandDetails(Guid Id, string Title, ErrandCategory Category, ErrandStatus Status, DateTimeOffset? ScheduledFor, DateTimeOffset CreatedAt, Guid? RunnerId, string? PreferredProvider, string? SpecialInstructions, MoneyDetails MerchandiseEstimate, MoneyDetails ServiceFee, MoneyDetails TotalEstimate, IReadOnlyList<ErrandStopDetails> Stops, IReadOnlyList<ErrandItemDetails> Items,decimal PackageWeightKg,PackageKind PackageKind);
public sealed record ErrandEstimate(Guid ErrandId, MoneyDetails Merchandise, MoneyDetails ServiceFee, MoneyDetails Total,PricingBreakdown Breakdown);
public sealed record ErrandTracking(Guid ErrandId, ErrandStatus Status, int CompletedStops, int TotalStops, ErrandStopDetails? CurrentStop, Guid? RunnerId);
public sealed record ConfirmErrandCompletion(string Code);
public sealed record CompletionCodeChallenge(string Code, string Hash);
public sealed record PagedErrands(IReadOnlyList<ErrandSummary> Items, int PageNumber, int PageSize, int TotalCount, int TotalPages);
public sealed record ErrandCategoryDetails(ErrandCategory Value, string Name, string Description, bool SupportsItems, bool SupportsPreferredProvider, bool SupportsPrescription);
public sealed record SetRunnerAvailability(bool Available);
public sealed record UpdateRunnerLocation(decimal Latitude, decimal Longitude);
public sealed record RunnerDashboard(RunnerStatus Status, bool IsAvailable, decimal Rating, int CompletedErrands, MoneyDetails AvailableBalance, int ActiveJobs,IReadOnlyList<RunnerSpecialty> Specialties);
public sealed record SetRunnerSpecialties(IReadOnlyList<RunnerSpecialty> Specialties);
public sealed record RunnerSpecialtyDetails(RunnerSpecialty Value,string Name,string Description);
public sealed record RunnerSpecialties(IReadOnlyList<RunnerSpecialty> Selected,IReadOnlyList<RunnerSpecialtyDetails> Available);
public sealed record NearbyRunnerCandidate(Guid RunnerId, string DisplayName, decimal Latitude,
    decimal Longitude, decimal Rating, int CompletedErrands, DateTimeOffset LocationUpdatedAt,
    bool HasProfilePicture, IReadOnlyList<RunnerSpecialty>? Specialties = null);
public sealed record NearbyRunnerSummary(Guid RunnerId, string DisplayName, decimal DistanceKm,
    decimal Rating, int CompletedErrands, DateTimeOffset LocationUpdatedAt, string? ProfilePictureUrl,
    IReadOnlyList<RunnerSpecialty>? Specialties = null);
public sealed record PagedNearbyRunners(IReadOnlyList<NearbyRunnerSummary> Items, int Page,
    int PageSize, int TotalCount, int TotalPages);
public sealed record RunnerJobSummary(Guid Id, string Title, ErrandCategory Category, ErrandStatus Status, int StopCount, MoneyDetails ExpectedEarnings, DateTimeOffset? ScheduledFor, DateTimeOffset CreatedAt, DateTimeOffset? LastStopCompletedAt);
public sealed record PagedRunnerJobs(IReadOnlyList<RunnerJobSummary> Items, int Page, int PageSize, int TotalCount, int TotalPages);
public sealed record RunnerJobDetails(ErrandDetails Errand, MoneyDetails ExpectedEarnings);
public sealed record PayoutRecipient(string RecipientCode, string AccountName, string AccountNumberLast4);
public sealed record PayoutSubmission(string Reference);
public sealed record PayoutBank(string Name, string Code, string Type, string Country, string Currency);
public sealed record SetPayoutAccount(string BankCode, string AccountNumber, bool InstantPayout);
public sealed record PayoutAccountDetails(string BankCode, string BankName, string AccountName, string MaskedAccountNumber, bool InstantPayout, DateTimeOffset UpdatedAt);
public sealed record RequestPayout(decimal Amount, string Currency = "NGN");
public sealed record PayoutDetails(Guid Id, MoneyDetails Amount, MoneyDetails Fee, RunnerPayoutStatus Status, string? ProviderReference, string? FailureReason, DateTimeOffset RequestedAt, DateTimeOffset? ProcessedAt);
public sealed record LedgerEntryDetails(Guid Id, RunnerLedgerEntryType Type, MoneyDetails Amount, string Description, Guid? ErrandId, Guid? PayoutId, DateTimeOffset CreatedAt);
public sealed record EarningsDashboard(MoneyDetails AvailableBalance, IReadOnlyList<LedgerEntryDetails> Transactions, int Page, int PageSize, int TotalCount);
public sealed record DocumentUpload(byte[] Data, string ContentType, string FileName);
public sealed record SubmitIdentityVerification(GovernmentIdType DocumentType, DocumentUpload Document);
public sealed record SubmitVehicleVerification(RunnerVehicleType VehicleType, string? PlateNumber, string? MakeModel, DocumentUpload? OwnershipDocument);
public sealed record ReviewRunnerVerification(string? Reason = null);
public sealed record RunnerVerificationDetails(Guid RunnerId, VerificationStatus Status, GovernmentIdType? GovernmentIdType, bool HasIdentityDocument, RunnerVehicleType? VehicleType, string? VehiclePlateNumber, string? VehicleMakeModel, bool HasOwnershipDocument, DateTimeOffset? SubmittedAt, DateTimeOffset? ReviewedAt, string? RejectionReason, int ProgressPercent, string? IdentityDocumentUrl = null, string? OwnershipDocumentUrl = null);
public sealed record PagedRunnerVerifications(IReadOnlyList<RunnerVerificationDetails> Items, int Page, int PageSize, int TotalCount, int TotalPages);
public sealed record RunnerOfferStop(Guid Id, int Sequence, StopType Type, string Address, decimal Latitude, decimal Longitude, string? Instructions);
public sealed record RunnerOfferSummary(Guid ErrandId, string Title, ErrandCategory Category, int StopCount, decimal DistanceKm, int EstimatedMinutes, MoneyDetails ExpectedEarnings, DateTimeOffset? ScheduledFor, RunnerOfferStop FirstStop);
public sealed record RunnerOfferDetails(RunnerOfferSummary Summary, string? PreferredProvider, string? SpecialInstructions, IReadOnlyList<RunnerOfferStop> Stops, IReadOnlyList<ErrandItemDetails> Items);
public sealed record PagedRunnerOffers(IReadOnlyList<RunnerOfferSummary> Items, int Page, int PageSize, int TotalCount, int TotalPages);
public sealed class PricingService : IPricingService
{
    private const decimal BaseFee = 2500m, AdditionalStopFee = 750m;
    public Money Estimate(int stopCount, decimal discount) { if (stopCount < 1) throw new DomainException("At least one stop is required."); var subtotal = BaseFee + Math.Max(0, stopCount - 2) * AdditionalStopFee; return new(subtotal * (1 - Math.Clamp(discount, 0, 100) / 100)); }
    public PricingQuote Quote(PricingRequest request)
    {
        if(request.Route is null||request.Route.Count<1)throw new DomainException("At least one stop is required.");
        if(request.PackageWeightKg is <0 or >100)throw new DomainException("Package weight must be between 0 and 100 kg.");
        var distance=Enumerable.Range(1,request.Route.Count-1).Sum(i=>Distance(request.Route[i-1],request.Route[i]));
        var distanceFee=Math.Max(0,distance-2m)*180m;
        var stopFee=Math.Max(0,request.Route.Count-2)*AdditionalStopFee;
        var weightFee=Math.Max(0,request.PackageWeightKg-5m)*100m;
        var handlingFee=request.PackageKind switch{PackageKind.Document or PackageKind.None=>0m,PackageKind.SmallParcel=>150m,PackageKind.MediumParcel=>350m,PackageKind.LargeParcel=>750m,PackageKind.Fragile=>600m,PackageKind.Perishable=>450m,_=>0m};
        var categoryMultiplier=request.Category switch{ErrandCategory.Grocery=>1.05m,ErrandCategory.Pharmacy=>1.08m,ErrandCategory.Laundry=>1.05m,ErrandCategory.Custom or ErrandCategory.Other=>1.12m,_=>1m};
        var hour=LagosTime(request.ServiceTime).Hour;
        var trafficMultiplier=hour is >=7 and <10 or >=16 and <20?1.15m:hour is >=22 or <5?1.25m:1m;
        var surge=Math.Clamp(request.SurgeMultiplier,1m,1.75m);
        var beforeDiscount=(BaseFee+distanceFee+stopFee+weightFee+handlingFee)*categoryMultiplier*trafficMultiplier*surge;
        var discount=beforeDiscount*Math.Clamp(request.MembershipDiscountPercent,0,30)/100m;
        var total=Math.Max(BaseFee,beforeDiscount-discount);total=Math.Ceiling(total/50m)*50m;
        var breakdown=new PricingBreakdown(BaseFee,Math.Round(distance,2),Math.Round(distanceFee,2),stopFee,weightFee,handlingFee,categoryMultiplier,trafficMultiplier,surge,Math.Round(discount,2),total,"NGN");
        return new(new Money(total,"NGN"),breakdown);
    }
    private static decimal Distance(PricingPoint a,PricingPoint b){const double radius=6371.0088;var lat1=(double)a.Latitude*Math.PI/180;var lat2=(double)b.Latitude*Math.PI/180;var dLat=lat2-lat1;var dLon=(double)(b.Longitude-a.Longitude)*Math.PI/180;var h=Math.Pow(Math.Sin(dLat/2),2)+Math.Cos(lat1)*Math.Cos(lat2)*Math.Pow(Math.Sin(dLon/2),2);return (decimal)(2*radius*Math.Asin(Math.Sqrt(h)));}
    private static DateTimeOffset LagosTime(DateTimeOffset value){try{return TimeZoneInfo.ConvertTime(value,TimeZoneInfo.FindSystemTimeZoneById("W. Central Africa Standard Time"));}catch(TimeZoneNotFoundException){return value.ToOffset(TimeSpan.FromHours(1));}}
}
public sealed class RunnerMatchingService(IRunnerRepository runners) : IRunnerMatchingService
{
    public async Task<Guid?> FindRunner(Errand errand, CancellationToken ct)
    {
        var specialty=RunnerSpecialtyCatalog.RequiredFor(errand);
        return (await runners.AvailableForErrand(errand.Id, ct)).OrderByDescending(x=>x.Specializations.Any(y=>y.Specialty==specialty)).ThenByDescending(x => x.Rating).ThenByDescending(x => x.CompletedErrands).Select(x => (Guid?)x.UserId).FirstOrDefault();
    }
}

public static class RunnerSpecialtyCatalog
{
    public static readonly IReadOnlyList<RunnerSpecialtyDetails> All=
    [
        new(RunnerSpecialty.GroceryShopping,"Grocery shopping","Shop for groceries and household essentials."),
        new(RunnerSpecialty.DoorToDoorDelivery,"Door-to-door delivery","Pickup and deliver parcels directly between locations."),
        new(RunnerSpecialty.MarketRuns,"Market runs","Purchase items from open markets and local vendors."),
        new(RunnerSpecialty.CustomErrands,"Custom errands","Handle customer-defined tasks that do not fit a standard category."),
        new(RunnerSpecialty.MultiStopErrands,"Multi-stop errands","Complete routes containing several ordered pickup, shopping, task, or delivery stops.")
    ];
    public static RunnerSpecialty RequiredFor(Errand errand)=>errand.Stops.Count>2?RunnerSpecialty.MultiStopErrands:errand.Category switch{ErrandCategory.Grocery=>RunnerSpecialty.GroceryShopping,ErrandCategory.Custom or ErrandCategory.Other=>RunnerSpecialty.CustomErrands,_=>RunnerSpecialty.DoorToDoorDelivery};
}
public sealed class RunnerCompensationPolicy(decimal runnerPercent, decimal payoutFee = 50m)
{
    public decimal RunnerPercent { get; } = runnerPercent is > 0 and <= 100 ? runnerPercent : throw new ArgumentOutOfRangeException(nameof(runnerPercent));
    public decimal PayoutFee { get; } = payoutFee >= 0 ? payoutFee : throw new ArgumentOutOfRangeException(nameof(payoutFee));
    public Money Calculate(Errand errand) => new(errand.ServiceFee * RunnerPercent / 100m, errand.Currency);
}
public sealed class ErrandService(IErrandRepository errands, IRunnerRepository runners, IRunnerFinanceRepository finance, IRunnerMatchingService matching, IPricingService pricing, RunnerCompensationPolicy compensation, INotificationPublisher notifications, ICurrentUser current, IClock clock, ICompletionCodeProtector? completionCodes = null, IPaymentRepository? payments = null, IVendorMarketplaceRepository? marketplace = null)
{
    public async Task<ErrandSummary> Create(CreateErrand command, CancellationToken ct)
    {
        EnsureCustomer();
        return await CreateForCustomer(current.UserId, command, null, ct);
    }

    public Task<ErrandSummary> CreateForAdmin(Guid customerId, CreateErrand command, Action<Errand> audit, CancellationToken ct) =>
        CreateForCustomer(customerId, command, audit, ct);

    private async Task<ErrandSummary> CreateForCustomer(Guid customerId, CreateErrand command, Action<Errand>? audit, CancellationToken ct)
    {
        if (command.Stops is null) throw new DomainException("Stops are required.");
        if (command.ScheduledFor < clock.UtcNow) throw new DomainException("Scheduled time cannot be in the past.");
        var merchandise = new Money(command.MerchandiseEstimate, command.Currency);
        var errand = new Errand(Guid.NewGuid(), customerId, command.Title, command.Category, command.ScheduledFor, command.PreferredProvider, command.SpecialInstructions,command.PackageWeightKg,command.PackageKind);
        foreach (var s in command.Stops.OrderBy(x => x.Sequence)) errand.AddStop(new(Guid.NewGuid(), s.Sequence, s.Type, s.Address, new(s.Latitude, s.Longitude), s.Instructions));
        foreach (var item in command.Items ?? []) errand.AddItem(new(Guid.NewGuid(), item.Name, item.Quantity, item.Unit, item.EstimatedUnitPrice));
        errand.RequestEstimate();
        var quote=pricing.Quote(new(command.Category,command.Stops.OrderBy(x=>x.Sequence).Select(x=>new PricingPoint(x.Latitude,x.Longitude)).ToList(),command.PackageWeightKg,command.PackageKind,command.ScheduledFor??clock.UtcNow));
        errand.SetEstimate(quote.Fee, merchandise);
        if (audit is not null)
        {
            errand.RequireManualAssignment();
            audit(errand);
        }
        await errands.Add(errand, ct);
        await errands.Save(ct);
        await notifications.Publish(customerId, NotificationType.ErrandUpdate,
            "Errand created", $"{errand.Title} has been created.", errand.Id, ct);
        await notifications.Publish(customerId, NotificationType.Payment,
            "Payment required", $"Pay for {errand.Title} to start finding a runner.", errand.Id, ct);
        return Map(errand);
    }
    public async Task<PagedErrands> List(bool? active, int page, int pageSize, CancellationToken ct)
    {
        EnsureCustomer();
        page = Math.Max(page, 1); pageSize = Math.Clamp(pageSize, 1, 100);
        var total = await errands.CountForUser(current.UserId, false, active, ct);
        var values = await errands.ListForUser(current.UserId, false, active, (page - 1) * pageSize, pageSize, ct);
        return new(values.Select(Map).ToList(), page, pageSize, total, total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize));
    }
    public async Task<PagedErrands> Search(string query, int pageNumber, int pageSize, CancellationToken ct)
    {
        EnsureCustomer();
        query = query?.Trim() ?? string.Empty;
        if (query.Length < 2) throw new ArgumentException("Search query must contain at least two characters.");
        if (query.Length > 100) throw new ArgumentException("Search query cannot exceed 100 characters.");
        pageNumber = Math.Max(pageNumber, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var total = await errands.CountSearchForCustomer(current.UserId, query, ct);
        var values = await errands.SearchForCustomer(current.UserId, query,
            (pageNumber - 1) * pageSize, pageSize, ct);
        return new(values.Select(Map).ToList(), pageNumber, pageSize, total,
            total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize));
    }
    public async Task<ErrandDetails> Get(Guid id, CancellationToken ct) => MapDetails(await Owned(id, false, ct));
    public async Task<ErrandDetails> UpdateUnpaid(Guid id, CreateErrand command, CancellationToken ct)
    {
        EnsureCustomer();
        var existing = await Owned(id, false, ct); existing.EnsureCanDeleteUnpaid();
        if (marketplace is not null && await marketplace.HasOrderForErrand(id, ct))
            throw new DomainException("Marketplace orders must be changed in the food cart before checkout.");
        ReplaceUnpaid(existing, command, pricing, clock.UtcNow);
        var payment = payments is null ? null : await payments.FindCurrentForErrand(id, ct);
        if (payment?.Status is PaymentStatus.Pending or PaymentStatus.Authorized) payment.MarkFailed(clock.UtcNow);
        await errands.Save(ct);
        await notifications.Publish(current.UserId, NotificationType.ErrandUpdate, "Errand updated",
            $"{existing.Title} and its estimate have been updated.", existing.Id, ct);
        return MapDetails(existing);
    }

    public static void ReplaceUnpaid(Errand existing, CreateErrand command, IPricingService pricing, DateTimeOffset now)
    {
        if (command.Stops is null || command.Stops.Count == 0) throw new DomainException("Stops are required.");
        if (command.ScheduledFor < now) throw new DomainException("Scheduled time cannot be in the past.");
        var replacement = new Errand(existing.Id, existing.CustomerId, command.Title, command.Category,
            command.ScheduledFor, command.PreferredProvider, command.SpecialInstructions,
            command.PackageWeightKg, command.PackageKind);
        foreach (var stop in command.Stops.OrderBy(x => x.Sequence))
            replacement.AddStop(new(Guid.NewGuid(), stop.Sequence, stop.Type, stop.Address,
                new(stop.Latitude, stop.Longitude), stop.Instructions));
        foreach (var item in command.Items ?? [])
            replacement.AddItem(new(Guid.NewGuid(), item.Name, item.Quantity, item.Unit, item.EstimatedUnitPrice));
        replacement.RequestEstimate();
        var quote = pricing.Quote(new(command.Category,
            command.Stops.OrderBy(x => x.Sequence).Select(x => new PricingPoint(x.Latitude, x.Longitude)).ToList(),
            command.PackageWeightKg, command.PackageKind, command.ScheduledFor ?? now));
        replacement.SetEstimate(quote.Fee, new Money(command.MerchandiseEstimate, command.Currency));
        existing.ReplaceUnpaid(replacement);
    }
    public async Task<ErrandEstimate> GetEstimate(Guid id, CancellationToken ct)
    {
        var e = await Owned(id, false, ct);
        var quote=pricing.Quote(new(e.Category,e.Stops.Select(x=>new PricingPoint(x.Location.Latitude,x.Location.Longitude)).ToList(),e.PackageWeightKg,e.PackageKind,e.ScheduledFor??e.CreatedAt));
        return new(e.Id, Money(e.MerchandiseEstimate, e.Currency), Money(e.ServiceFee, e.Currency), Money(e.TotalEstimate, e.Currency),quote.Breakdown with { Total=e.ServiceFee });
    }
    public async Task<ErrandSummary> Cancel(Guid id, CancellationToken ct)
    {
        var e = await Owned(id, false, ct);
        var runnerId = e.RunnerId;
        var previous = e.Status == ErrandStatus.Disputed ? await errands.StatusBeforeDispute(id, ct) : e.Status;
        e.Cancel(current.UserId);
        if (runnerId is Guid idOfRunner && previous is { } status && Errand.IsAcceptedRunnerWork(status))
        {
            var runner = await runners.Find(idOfRunner, ct);
            if (runner?.Status == RunnerStatus.Busy) runner.ReleaseAssignment();
        }
        await errands.Save(ct);
        if (runnerId is Guid cancelledRunner) await notifications.Publish(cancelledRunner, NotificationType.ErrandUpdate, "Errand cancelled", e.Title, e.Id, ct);
        return Map(e);
    }
    public async Task DeleteUnpaid(Guid id, CancellationToken ct)
    {
        var e = await Owned(id, false, ct);
        e.EnsureCanDeleteUnpaid();
        errands.Remove(e);
        await errands.Save(ct);
    }
    public async Task<ErrandSummary> ConfirmCompletion(Guid id, CancellationToken ct)
    {
        var e = await Owned(id, false, ct); e.ConfirmCompletion(current.UserId);
        await CreditCompletedErrand(e, ct);
        return Map(e);
    }
    public async Task<ErrandSummary> ConfirmCompletionWithCode(Guid id, ConfirmErrandCompletion request, CancellationToken ct)
    {
        var e = await Owned(id, true, ct);
        if (e.Status != ErrandStatus.AwaitingConfirmation || string.IsNullOrWhiteSpace(e.CompletionCodeHash))
            throw new DomainException("This errand is not waiting for a completion code.");
        if (e.CompletionCodeFailedAttempts >= 5)
            throw new DomainException("Too many incorrect confirmation attempts. Ask the customer to confirm completion.");
        if (completionCodes is null || !completionCodes.Verify(e.Id, request.Code, e.CompletionCodeHash))
        {
            e.RecordInvalidCompletionCode();
            await errands.Save(ct);
            throw new DomainException("The confirmation code is incorrect.");
        }
        e.ConfirmCompletionByRunner(current.UserId);
        await CreditCompletedErrand(e, ct);
        return Map(e);
    }
    private async Task CreditCompletedErrand(Errand e, CancellationToken ct)
    {
        if (marketplace is not null && await marketplace.FindOrderForErrand(e.Id, ct) is { } order)
        {
            var payment = payments is null ? null : await payments.FindCurrentForErrand(e.Id, ct);
            order.CreditWallet(e, payment, clock.UtcNow);
        }
        if (e.RunnerId is Guid runnerId)
        {
            var runner = await runners.Find(runnerId, ct) ?? throw new KeyNotFoundException("Runner not found.");
            runner.CompleteErrand();
            if (!await finance.HasEarning(e.Id, ct))
                finance.AddLedgerEntry(new RunnerLedgerEntry(Guid.NewGuid(), runnerId, e.Id, null, RunnerLedgerEntryType.Earning, compensation.Calculate(e), $"Completed errand - {e.Title}", clock.UtcNow));
        }
        await errands.Save(ct);
        if (e.RunnerId is Guid paidRunner)
            await notifications.Publish(paidRunner, NotificationType.Payment, "Earnings available", $"Your earnings for {e.Title} are now available on your dashboard.", e.Id, ct);
        await notifications.Publish(e.CustomerId, NotificationType.ErrandUpdate,
            "Errand completed", $"{e.Title} has been completed successfully.", e.Id, ct);
    }
    public async Task<ErrandTracking> Track(Guid id, CancellationToken ct)
    {
        var e = await Owned(id, false, ct);
        var completed = e.Stops.Count(x => x.Status == StopStatus.Completed);
        var current = e.Stops.FirstOrDefault(x => x.Status is StopStatus.Active or StopStatus.Pending);
        return new(e.Id, e.Status, completed, e.Stops.Count, current is null ? null : MapStop(current), e.RunnerId);
    }
    public async Task<ErrandSummary> Match(Guid id, CancellationToken ct)
    {
        var (e, runnerId) = await runners.InAssignmentTransaction(async () =>
        {
            var errand = await Owned(id, false, ct);
            if (errand.RequiresManualAssignment) throw new DomainException("This errand is awaiting assignment by an administrator.");
            errand.BeginMatching();
            var eligible = await matching.FindRunner(errand, ct) ?? throw new DomainException("No eligible runner is currently available.");
            if (await runners.HasDeclinedOffer(eligible, id, ct)) throw new DomainException("This runner has declined the errand.");
            errand.AssignRunner(eligible);
            await errands.Save(ct);
            return (errand, eligible);
        }, ct);
        await NotifyRunnerAssignment(e, runnerId, ct);
        return Map(e);
    }

    public async Task<ErrandSummary> AssignForAdmin(Guid id, Guid runnerId, Action<Errand> audit, CancellationToken ct)
    {
        var errand = await runners.InAssignmentTransaction(async () =>
        {
            var value = await errands.Find(id, ct) ?? throw new KeyNotFoundException("Errand not found.");
            value.BeginMatching();
            if (await runners.FindEligibleForErrand(id, runnerId, ct) is null)
                throw new DomainException("The selected runner is unavailable or has declined this errand.");
            value.RequireManualAssignment();
            value.AssignRunner(runnerId);
            audit(value);
            await errands.Save(ct);
            return value;
        }, ct);
        await NotifyRunnerAssignment(errand, runnerId, ct);
        return Map(errand);
    }

    private async Task NotifyRunnerAssignment(Errand errand, Guid runnerId, CancellationToken ct)
    {
        await notifications.Publish(runnerId, NotificationType.NewAssignment, "New errand assignment", errand.Title, errand.Id, ct);
        await notifications.Publish(errand.CustomerId, NotificationType.ErrandUpdate, "Runner matched",
            $"A runner has been matched with {errand.Title}.", errand.Id, ct);
    }
    public async Task<ErrandSummary> Accept(Guid id, CancellationToken ct)
    {
        var e = await runners.InAssignmentTransaction(async () =>
        {
            var errand = await Owned(id, true, ct);
            if (await runners.HasDeclinedOffer(current.UserId, id, ct)) throw new DomainException("This errand has been declined.");
            var runner = await runners.Find(current.UserId, ct) ?? throw new KeyNotFoundException("Runner not found.");
            runner.Assign();
            errand.Accept(current.UserId);
            foreach (var pending in await errands.PendingAssignments(current.UserId, ct))
                if (pending.Id != id) pending.Decline(current.UserId);
            await errands.Save(ct);
            return errand;
        }, ct);
        await notifications.Publish(e.CustomerId, NotificationType.ErrandUpdate, "Runner accepted your errand", e.Title, e.Id, ct);
        return Map(e);
    }

    public Task<ErrandSummary> Decline(Guid id, CancellationToken ct) => runners.InAssignmentTransaction(async () =>
    {
        var errand = await Owned(id, true, ct);
        errand.Decline(current.UserId);
        if (!await runners.HasDeclinedOffer(current.UserId, id, ct))
            runners.AddDeclinedOffer(new RunnerDeclinedOffer(current.UserId, id, clock.UtcNow));
        await errands.Save(ct);
        return Map(errand);
    }, ct);
    public async Task<ErrandSummary> StartJourney(Guid id, CancellationToken ct) { var e = await Owned(id, true, ct); e.StartJourney(current.UserId); await errands.Save(ct); await notifications.Publish(e.CustomerId, NotificationType.ErrandUpdate, "Runner is on the way", e.Title, e.Id, ct); return Map(e); }
    public async Task<ErrandSummary> StartStop(Guid id, Guid stopId, CancellationToken ct) { var e = await Owned(id, true, ct); e.StartStop(current.UserId, stopId); await errands.Save(ct); var stop = e.Stops.Single(x => x.Id == stopId); await notifications.Publish(e.CustomerId, NotificationType.ErrandUpdate, "Runner reached a stop", $"Stop {stop.Sequence} of {e.Stops.Count} is in progress.", e.Id, ct); return Map(e); }
    public async Task<ErrandSummary> CompleteStop(Guid id, Guid stopId, CancellationToken ct) { var e = await Owned(id, true, ct); e.CompleteStop(current.UserId, stopId, clock.UtcNow); string? code = null; if (e.Status == ErrandStatus.AwaitingConfirmation) { var challenge = completionCodes?.Generate(e.Id) ?? throw new InvalidOperationException("Completion code protection is not configured."); code = challenge.Code; e.IssueCompletionCode(challenge.Hash, clock.UtcNow); } await errands.Save(ct); await notifications.Publish(e.CustomerId, NotificationType.ErrandUpdate, "Errand stop completed", $"Progress: {e.Stops.Count(x => x.Status == StopStatus.Completed)} of {e.Stops.Count} stops.", e.Id, ct); if (code is not null) await notifications.Publish(e.CustomerId, NotificationType.System, "Your delivery confirmation code", $"Give code {code} to your runner only after you receive your errand.", e.Id, ct); return Map(e); }
    public async Task<ErrandParticipants> GetParticipants(Guid id, IAuthenticationService accounts, CancellationToken ct)
    {
        var errand = await errands.Find(id, ct) ?? throw new KeyNotFoundException("Errand not found.");
        if (errand.CustomerId != current.UserId && errand.RunnerId != current.UserId)
            throw new UnauthorizedAccessException();
        static ErrandParticipant? MapParticipant(AccountDetails? account) => account is null ? null :
            new(account.Id, account.DisplayName, account.PhoneNumber, account.ProfilePictureUrl, account.ProfilePictureUpdatedAt,account.Rating,account.ReviewCount,account.Bio);
        var customer = await accounts.GetAccount(errand.CustomerId, ct);
        var runner = errand.RunnerId is Guid runnerId ? await accounts.GetAccount(runnerId, ct) : null;
        return new(MapParticipant(customer), MapParticipant(runner));
    }
    private async Task<Errand> Owned(Guid id, bool runner, CancellationToken ct) { var e = await errands.Find(id, ct) ?? throw new KeyNotFoundException("Errand not found."); var owner = runner ? e.RunnerId : e.CustomerId; if (owner != current.UserId) throw new UnauthorizedAccessException(); return e; }
    private void EnsureCustomer() { if (!current.IsInRole("Customer")) throw new UnauthorizedAccessException(); }
    private static MoneyDetails Money(decimal amount, string currency) => new(amount, currency);
    private static ErrandSummary Map(Errand e) => new(e.Id, e.Title, e.Category, e.Status, e.Stops.Count, e.RunnerId, Money(e.TotalEstimate, e.Currency), e.CreatedAt);
    private static ErrandStopDetails MapStop(ErrandStop s) => new(s.Id, s.Sequence, s.Type, s.Address, s.Location.Latitude, s.Location.Longitude, s.Instructions, s.Status, s.CompletedAt);
    private static ErrandDetails MapDetails(Errand e) => new(e.Id, e.Title, e.Category, e.Status, e.ScheduledFor, e.CreatedAt, e.RunnerId, e.PreferredProvider, e.SpecialInstructions, Money(e.MerchandiseEstimate, e.Currency), Money(e.ServiceFee, e.Currency), Money(e.TotalEstimate, e.Currency), e.Stops.Select(MapStop).ToList(), e.Items.Select(i => new ErrandItemDetails(i.Id, i.Name, i.Quantity, i.Unit, i.EstimatedUnitPrice)).ToList(),e.PackageWeightKg,e.PackageKind);
    public static ErrandDetails ToDetails(Errand e) => MapDetails(e);
}

public sealed record ErrandParticipant(Guid Id, string DisplayName, string? PhoneNumber, string? ProfilePictureUrl, DateTimeOffset? ProfilePictureUpdatedAt,decimal Rating,int ReviewCount,string? Bio = null);
public sealed record ErrandParticipants(ErrandParticipant? Customer, ErrandParticipant? Runner);
