using ErrandRuns.Application;
using System.Globalization;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Communications;
using ErrandRuns.Domain.Payments;
using ErrandRuns.Domain.Runners;
using ErrandRuns.Domain.Reviews;
using ErrandRuns.Domain.Security;
using ErrandRuns.Domain.Users;
using ErrandRuns.Domain.Vendors;
using ErrandRuns.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
namespace ErrandRuns.Infrastructure;

public sealed class ErrandRunsDbContext(DbContextOptions<ErrandRunsDbContext> options) : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Vendor> Vendors => Set<Vendor>();
    public DbSet<VendorPayoutAccount> VendorPayoutAccounts => Set<VendorPayoutAccount>();
    public DbSet<VendorWithdrawal> VendorWithdrawals => Set<VendorWithdrawal>();
    public DbSet<ErrandImage> ErrandImages => Set<ErrandImage>();
    public DbSet<VendorVerification> VendorVerifications => Set<VendorVerification>();
    public DbSet<VendorProduct> VendorProducts => Set<VendorProduct>();
    public DbSet<VendorOrder> VendorOrders => Set<VendorOrder>();
    public DbSet<VendorPromotion> VendorPromotions => Set<VendorPromotion>();
    public DbSet<ProductWishlistItem> ProductWishlistItems => Set<ProductWishlistItem>();
    public DbSet<AdminAuditEvent> AdminAuditEvents => Set<AdminAuditEvent>();
    public DbSet<AdminDispatch> AdminDispatches => Set<AdminDispatch>();
    public DbSet<ErrandDispute> ErrandDisputes => Set<ErrandDispute>();
    private static Money ParseMoney(string value)
    {
        var separator = value.IndexOf('|');
        return new(decimal.Parse(value[..separator], CultureInfo.InvariantCulture), value[(separator + 1)..]);
    }
    public DbSet<Errand> Errands => Set<Errand>(); public DbSet<RunnerProfile> Runners => Set<RunnerProfile>(); public DbSet<RunnerVerification> RunnerVerifications => Set<RunnerVerification>(); public DbSet<RunnerDeclinedOffer> RunnerDeclinedOffers => Set<RunnerDeclinedOffer>(); public DbSet<Payment> Payments => Set<Payment>(); public DbSet<RunnerLedgerEntry> RunnerLedger => Set<RunnerLedgerEntry>(); public DbSet<RunnerPayoutAccount> RunnerPayoutAccounts => Set<RunnerPayoutAccount>(); public DbSet<RunnerPayout> RunnerPayouts => Set<RunnerPayout>(); public DbSet<UserNotification> Notifications => Set<UserNotification>(); public DbSet<Conversation> Conversations => Set<Conversation>(); public DbSet<VoiceCallSession> VoiceCalls => Set<VoiceCallSession>(); public DbSet<SavedLocation> SavedLocations => Set<SavedLocation>(); public DbSet<PhoneVerificationChallenge> PhoneVerificationChallenges => Set<PhoneVerificationChallenge>(); public DbSet<ErrandReview> Reviews => Set<ErrandReview>(); public DbSet<AccountSession> AccountSessions=>Set<AccountSession>(); public DbSet<LoginChallenge> LoginChallenges=>Set<LoginChallenge>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.HasDefaultSchema("app");
        b.Entity<Payment>().Property(x => x.ProviderEnvironment).HasMaxLength(16);
        b.Entity<VendorWithdrawal>(e =>
        {
            e.ToTable("VendorWithdrawals", "payments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Reference).HasMaxLength(80);
            e.Property(x => x.IdempotencyKey).HasMaxLength(120);
            e.Property(x => x.Environment).HasMaxLength(16);
            e.Property(x => x.RecipientCode).HasMaxLength(120);
            e.Property<byte[]>("RowVersion").IsRowVersion();
            e.HasIndex(x => x.Reference).IsUnique();
            e.HasIndex(x => new { x.VendorId, x.IdempotencyKey }).IsUnique();
            e.HasIndex(x => new { x.VendorId, x.Environment, x.Status });
            e.HasOne<Vendor>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<VendorOrder>().Property<byte[]>("RowVersion").IsRowVersion();
        b.Entity<VendorPayoutAccount>(e =>
        {
            e.ToTable("VendorPayoutAccounts", "payments");
            e.HasKey(x => x.VendorId);
            e.Property(x => x.BankCode).HasMaxLength(20);
            e.Property(x => x.BankName).HasMaxLength(120);
            e.Property(x => x.AccountName).HasMaxLength(160);
            e.Property(x => x.AccountNumberLast4).HasMaxLength(4);
            e.Property(x => x.RecipientCode).HasMaxLength(120);
            e.Property(x => x.Environment).HasMaxLength(16);
            e.HasOne<Vendor>().WithOne().HasForeignKey<VendorPayoutAccount>(x => x.VendorId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Errand>().HasIndex(x => new { x.RunnerId, x.Status });
        b.Entity<AdminDispatch>(e =>
        {
            e.ToTable("AdminDispatches", "administration");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(160);
            e.Property(x => x.Body).HasMaxLength(5000);
            e.Property(x => x.RecipientUserIdsJson).HasMaxLength(2000);
            e.HasIndex(x => new { x.Channel, x.CreatedAt });
            e.HasIndex(x => x.CreatedAt);
        });
        // Keep identity data separate from operational errand data. This also
        // makes retention and access policies easier to apply independently.
        b.Entity<ApplicationUser>(e => { e.ToTable("Users", "identity"); e.Property(x => x.DisplayName).HasMaxLength(120); e.Property(x => x.PhoneNumber).HasMaxLength(32); e.Property(x => x.Bio).HasMaxLength(300); e.Property(x => x.ProfilePictureContentType).HasMaxLength(32); e.HasIndex(x => x.PhoneNumber).IsUnique().HasFilter("[PhoneNumber] IS NOT NULL"); e.HasIndex(x => new { x.JoinedAt, x.Id }).IsDescending(true, false); });
        b.Entity<IdentityRole<Guid>>().ToTable("Roles", "identity");
        b.Entity<IdentityUserRole<Guid>>().ToTable("UserRoles", "identity");
        b.Entity<IdentityUserClaim<Guid>>().ToTable("UserClaims", "identity");
        b.Entity<IdentityUserLogin<Guid>>().ToTable("UserLogins", "identity");
        b.Entity<IdentityRoleClaim<Guid>>().ToTable("RoleClaims", "identity");
        b.Entity<IdentityUserToken<Guid>>().ToTable("UserTokens", "identity");
        b.Entity<PhoneVerificationChallenge>(e => { e.ToTable("PhoneVerificationChallenges", "identity"); e.HasKey(x => x.Id); e.Property(x => x.PhoneNumber).HasMaxLength(32); e.HasIndex(x => new { x.UserId, x.SentAt }); e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade); });
        b.Entity<SavedLocation>(e => { e.ToTable("SavedLocations", "identity"); e.HasKey(x => x.Id); e.Property(x => x.Label).HasMaxLength(60); e.Property(x => x.Address).HasMaxLength(500); e.Property(x => x.Latitude).HasPrecision(9, 6); e.Property(x => x.Longitude).HasPrecision(9, 6); e.Property(x => x.Landmark).HasMaxLength(240); e.Property(x => x.DeliveryInstructions).HasMaxLength(1000); e.Property(x => x.GooglePlaceId).HasMaxLength(255); e.Property(x => x.AddressComponentsJson).HasMaxLength(16000); e.HasIndex(x => new { x.UserId, x.UpdatedAt }); e.HasIndex(x => new { x.UserId, x.IsDefault }).IsUnique().HasFilter("[IsDefault] = 1"); e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade); e.HasMany(x => x.PreferredCategories).WithOne().HasForeignKey(x => x.SavedLocationId).OnDelete(DeleteBehavior.Cascade); e.Navigation(x => x.PreferredCategories).UsePropertyAccessMode(PropertyAccessMode.Field); });
        b.Entity<SavedLocationCategory>(e => { e.ToTable("SavedLocationCategories", "identity"); e.HasKey(x => new { x.SavedLocationId, x.Category }); });
        b.Entity<Errand>(e => { e.ToTable("Errands"); e.HasKey(x => x.Id); e.Property(x => x.Title).HasMaxLength(160); e.Property(x => x.PreferredProvider).HasMaxLength(160); e.Property(x => x.SpecialInstructions).HasMaxLength(1000); e.Property(x => x.CompletionCodeHash).HasMaxLength(128); e.Property(x => x.MerchandiseEstimate).HasPrecision(18, 2); e.Property(x => x.ServiceFee).HasPrecision(18, 2); e.Property(x=>x.PackageWeightKg).HasPrecision(8,2); e.Property(x => x.Currency).HasMaxLength(3); e.Ignore(x => x.TotalEstimate); e.Property(x => x.RowVersion).IsRowVersion(); e.HasIndex(x => new { x.CustomerId, x.CreatedAt }); e.OwnsMany(x => x.Stops, s => { s.ToTable("ErrandStops"); s.WithOwner().HasForeignKey("ErrandId"); s.HasKey(x => x.Id); s.Property(x => x.Id).ValueGeneratedNever(); s.HasIndex("ErrandId", nameof(ErrandStop.Sequence)).IsUnique(); s.Property(x => x.Address).HasMaxLength(500); s.OwnsOne(x => x.Location, g => { g.Property(x => x.Latitude).HasPrecision(9, 6); g.Property(x => x.Longitude).HasPrecision(9, 6); }); }); e.OwnsMany(x => x.Items, i => { i.ToTable("ErrandItems"); i.WithOwner().HasForeignKey("ErrandId"); i.HasKey(x => x.Id); i.Property(x => x.Id).ValueGeneratedNever(); i.Property(x => x.Name).HasMaxLength(160); i.Property(x => x.Unit).HasMaxLength(40); i.Property(x => x.EstimatedUnitPrice).HasPrecision(18, 2); }); });
        b.Entity<ErrandImage>(e =>
        {
            e.ToTable("ErrandImages", "app");
            e.HasKey(x => x.Id);
            e.Property(x => x.ContentType).HasMaxLength(40);
            e.HasIndex(x => new { x.ErrandId, x.CreatedAt });
            e.HasOne<Errand>().WithMany().HasForeignKey(x => x.ErrandId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<RunnerProfile>(e => { e.ToTable("RunnerProfiles", "runners"); e.HasKey(x => x.UserId); e.Property(x => x.Rating).HasPrecision(3, 2); e.Property(x => x.CurrentLatitude).HasPrecision(9, 6); e.Property(x => x.CurrentLongitude).HasPrecision(9, 6); e.HasIndex(x => x.Status); e.HasIndex(x => new { x.Status, x.LocationUpdatedAt, x.CurrentLatitude, x.CurrentLongitude }); e.HasOne<ApplicationUser>().WithOne().HasForeignKey<RunnerProfile>(x => x.UserId).OnDelete(DeleteBehavior.Cascade); });
        b.Entity<RunnerSpecialization>(e=>{e.ToTable("RunnerSpecializations","runners");e.HasKey(x=>new{x.RunnerId,x.Specialty});e.HasIndex(x=>x.Specialty);e.HasOne<RunnerProfile>().WithMany(x=>x.Specializations).HasForeignKey(x=>x.RunnerId).OnDelete(DeleteBehavior.Cascade);});
        b.Entity<RunnerDeclinedOffer>(e => { e.ToTable("RunnerDeclinedOffers", "runners"); e.HasKey(x => new { x.RunnerId, x.ErrandId }); e.HasIndex(x => new { x.RunnerId, x.DeclinedAt }); e.HasOne<RunnerProfile>().WithMany().HasForeignKey(x => x.RunnerId).OnDelete(DeleteBehavior.Cascade); e.HasOne<Errand>().WithMany().HasForeignKey(x => x.ErrandId).OnDelete(DeleteBehavior.Cascade); });
        b.Entity<RunnerVerification>(e => { e.ToTable("RunnerVerifications", "runners"); e.HasKey(x => x.RunnerId); e.Property(x => x.IdentityDocumentKey).HasMaxLength(500); e.Property(x => x.VehiclePlateNumber).HasMaxLength(32); e.Property(x => x.VehicleMakeModel).HasMaxLength(160); e.Property(x => x.OwnershipDocumentKey).HasMaxLength(500); e.Property(x => x.RejectionReason).HasMaxLength(500); e.Property(x => x.RowVersion).IsRowVersion(); e.HasIndex(x => new { x.Status, x.SubmittedAt }); e.HasOne<RunnerProfile>().WithOne().HasForeignKey<RunnerVerification>(x => x.RunnerId).OnDelete(DeleteBehavior.Cascade); });
        b.Entity<Payment>(e =>
        {
            e.ToTable("Payments", "payments"); e.HasKey(x => x.Id); e.Property(x => x.RowVersion).IsRowVersion();
            e.Property(x => x.IdempotencyKey).HasMaxLength(120); e.Property(x => x.ProviderReference).HasMaxLength(160);
            e.Property(x => x.Provider).HasMaxLength(40); e.Property(x => x.PaymentMethod).HasMaxLength(40);
            e.Property(x => x.CheckoutUrl).HasMaxLength(2048); e.Property(x => x.AccessCode).HasMaxLength(160);
            e.HasIndex(x => x.IdempotencyKey).IsUnique(); e.HasIndex(x => x.ErrandId);
            e.HasIndex(x => x.ProviderReference).IsUnique().HasFilter("[ProviderReference] <> ''");
            // The in-memory provider cannot materialize Money's complex properties.
            if (Database.IsInMemory())
                e.Property(x => x.Amount).HasConversion(
                    money => money.Amount.ToString(CultureInfo.InvariantCulture) + "|" + money.Currency,
                    value => ParseMoney(value));
            else
                e.ComplexProperty(x => x.Amount, m =>
                {
                    m.Property(x => x.Amount).HasColumnName("Amount").HasPrecision(18, 2);
                    m.Property(x => x.Currency).HasColumnName("Currency").HasMaxLength(3);
                });
        });
        b.Entity<RunnerLedgerEntry>(e => { e.ToTable("RunnerLedger", "payments"); e.HasKey(x => x.Id); e.Property(x => x.Amount).HasPrecision(18, 2); e.Property(x => x.Currency).HasMaxLength(3); e.Property(x => x.Description).HasMaxLength(240); e.HasIndex(x => x.RunnerId); e.HasIndex(x => x.ErrandId).IsUnique().HasFilter("[ErrandId] IS NOT NULL"); e.HasIndex(x => new { x.PayoutId, x.Type }).IsUnique().HasFilter("[PayoutId] IS NOT NULL"); });
        b.Entity<RunnerPayoutAccount>(e => { e.ToTable("RunnerPayoutAccounts", "payments"); e.HasKey(x => x.RunnerId); e.Property(x => x.BankCode).HasMaxLength(20); e.Property(x => x.BankName).HasMaxLength(120); e.Property(x => x.AccountName).HasMaxLength(160); e.Property(x => x.AccountNumberLast4).HasMaxLength(4); e.Property(x => x.RecipientCode).HasMaxLength(120); });
        b.Entity<RunnerPayout>(e => { e.ToTable("RunnerPayouts", "payments"); e.HasKey(x => x.Id); e.Property(x => x.Amount).HasPrecision(18, 2); e.Property(x => x.Fee).HasPrecision(18, 2); e.Property(x => x.Currency).HasMaxLength(3); e.Property(x => x.IdempotencyKey).HasMaxLength(120); e.Property(x => x.ProviderReference).HasMaxLength(160); e.Property(x => x.FailureReason).HasMaxLength(500); e.Property(x => x.RowVersion).IsRowVersion(); e.HasIndex(x => new { x.RunnerId, x.IdempotencyKey }).IsUnique(); e.HasIndex(x => x.ProviderReference).IsUnique().HasFilter("[ProviderReference] <> ''"); });
        b.Entity<UserNotification>(e => { e.ToTable("Notifications", "notifications"); e.HasKey(x => x.Id); e.Property(x => x.Title).HasMaxLength(160); e.Property(x => x.Body).HasMaxLength(1000); e.HasIndex(x => new { x.RecipientId, x.CreatedAt }); e.HasIndex(x => new { x.RecipientId, x.ReadAt }); });
        b.Entity<VendorVerification>(e =>
        {
            e.ToTable("VendorVerifications", "marketplace");
            e.HasKey(x => x.VendorId);
            e.Property(x => x.LegalBusinessName).HasMaxLength(160);
            e.Property(x => x.RegistrationNumber).HasMaxLength(80);
            e.Property(x => x.DocumentContentType).HasMaxLength(40);
            e.Property(x => x.ReviewReason).HasMaxLength(500);
            e.Property(x => x.Revision).IsConcurrencyToken();
            e.HasIndex(x => new { x.Status, x.SubmittedAt });
            e.HasOne<Vendor>().WithOne().HasForeignKey<VendorVerification>(x => x.VendorId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Conversation>(e => { e.ToTable("Conversations", "communications"); e.HasKey(x => x.Id); e.HasIndex(x => x.ErrandId).IsUnique(); e.HasIndex(x => x.CustomerId); e.HasIndex(x => x.RunnerId); e.OwnsMany(x => x.Messages, m => { m.ToTable("Messages", "communications"); m.WithOwner().HasForeignKey("ConversationId"); m.HasKey(x => x.Id); m.Property(x => x.Body).HasMaxLength(2000); m.HasIndex("ConversationId", nameof(ChatMessage.SentAt)); }); });
        b.Entity<VoiceCallSession>(e => { e.ToTable("VoiceCalls", "communications"); e.HasKey(x => x.Id); e.Property(x => x.EndReason).HasMaxLength(240); e.HasIndex(x => new { x.ConversationId, x.CreatedAt }); e.HasIndex(x => new { x.CalleeId, x.Status }); });
        b.Entity<ErrandReview>(e=>{e.ToTable("ErrandReviews","reviews");e.HasKey(x=>x.Id);e.Property(x=>x.Comment).HasMaxLength(1000);e.HasIndex(x=>new{x.ErrandId,x.ReviewerId}).IsUnique();e.HasIndex(x=>new{x.RevieweeId,x.CreatedAt});e.HasOne<Errand>().WithMany().HasForeignKey(x=>x.ErrandId).OnDelete(DeleteBehavior.Cascade);e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x=>x.ReviewerId).OnDelete(DeleteBehavior.NoAction);e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x=>x.RevieweeId).OnDelete(DeleteBehavior.NoAction);});
        b.Entity<AccountSession>(e=>{e.ToTable("AccountSessions","identity");e.HasKey(x=>x.Id);e.Property(x=>x.RefreshTokenHash).HasMaxLength(64);e.Property(x=>x.DeviceName).HasMaxLength(120);e.Property(x=>x.Platform).HasMaxLength(40);e.Property(x=>x.UserAgent).HasMaxLength(500);e.Property(x=>x.IpAddress).HasMaxLength(64);e.HasIndex(x=>x.RefreshTokenHash).IsUnique();e.HasIndex(x=>new{x.UserId,x.LastSeenAt});e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x=>x.UserId).OnDelete(DeleteBehavior.Cascade);});
        b.Entity<LoginChallenge>(e=>{e.ToTable("LoginChallenges","identity");e.HasKey(x=>x.Id);e.Property(x=>x.Method).HasMaxLength(20);e.Property(x=>x.CodeHash).HasMaxLength(64);e.HasIndex(x=>new{x.UserId,x.CreatedAt});e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x=>x.UserId).OnDelete(DeleteBehavior.Cascade);});
        b.Entity<AdminAuditEvent>(e=>{e.ToTable("AdminAuditEvents","administration");e.HasKey(x=>x.Id);e.Property(x=>x.Action).HasMaxLength(100);e.Property(x=>x.ResourceType).HasMaxLength(80);e.Property(x=>x.ResourceId).HasMaxLength(120);e.Property(x=>x.Summary).HasMaxLength(1000);e.Property(x=>x.IpAddress).HasMaxLength(64);e.HasIndex(x=>new{x.OccurredAt,x.Id});e.HasIndex(x=>new{x.ActorId,x.OccurredAt});});
        b.Entity<ErrandDispute>(e=>{e.ToTable("ErrandDisputes","support");e.HasKey(x=>x.Id);e.Property(x=>x.Reason).HasMaxLength(1000);e.Property(x=>x.Resolution).HasMaxLength(1000);e.HasIndex(x=>new{x.Status,x.OpenedAt});e.HasIndex(x=>x.ErrandId);e.HasOne<Errand>().WithMany().HasForeignKey(x=>x.ErrandId).OnDelete(DeleteBehavior.Restrict);});
        b.Entity<Vendor>(e=>{e.ToTable("Vendors","marketplace");e.HasKey(x=>x.Id);e.Property(x=>x.Name).HasMaxLength(160);e.Property(x=>x.Address).HasMaxLength(500);e.Property(x=>x.Latitude).HasPrecision(9,6);e.Property(x=>x.Longitude).HasPrecision(9,6);e.Property(x=>x.LogoData).HasMaxLength(5*1024*1024);e.Property(x=>x.LogoContentType).HasMaxLength(40);e.Property(x=>x.BannerData).HasMaxLength(5*1024*1024);e.Property(x=>x.BannerContentType).HasMaxLength(40);e.Property(x=>x.IsApproved).HasDefaultValue(true).ValueGeneratedNever();e.HasIndex(x=>x.OwnerId).IsUnique();e.HasIndex(x=>new{x.Type,x.IsActive});e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x=>x.OwnerId).OnDelete(DeleteBehavior.Restrict);});
        b.Entity<VendorProduct>(e=>{e.ToTable("VendorProducts","marketplace");e.HasKey(x=>x.Id);e.Property(x=>x.Name).HasMaxLength(160);e.Property(x=>x.Description).HasMaxLength(2000);e.Property(x=>x.Department).HasMaxLength(120);e.Property(x=>x.PackageDescription).HasMaxLength(100);e.Property(x=>x.Price).HasPrecision(18,2);e.Property(x=>x.Currency).HasMaxLength(3);e.Property(x=>x.ImageUrl).HasMaxLength(2048);e.Property(x=>x.ImageData).HasMaxLength(5*1024*1024);e.Property(x=>x.ImageContentType).HasMaxLength(40);e.HasIndex(x=>new{x.VendorId,x.IsAvailable});e.HasIndex(x=>new{x.Department,x.IsAvailable});e.HasOne<Vendor>().WithMany().HasForeignKey(x=>x.VendorId).OnDelete(DeleteBehavior.Cascade);});
        b.Entity<VendorOrder>(e=>{e.ToTable("VendorOrders","marketplace");e.HasKey(x=>x.Id);e.Property(x=>x.DeliveryAddress).HasMaxLength(500);e.Property(x=>x.DeliveryLatitude).HasPrecision(9,6);e.Property(x=>x.DeliveryLongitude).HasPrecision(9,6);e.Property(x=>x.Subtotal).HasPrecision(18,2);e.Property(x=>x.DeliveryFee).HasPrecision(18,2);e.Property(x=>x.Currency).HasMaxLength(3);e.Property(x=>x.Notes).HasMaxLength(1000);e.Ignore(x=>x.Total);e.HasIndex(x=>new{x.VendorId,x.CreatedAt});e.HasIndex(x=>new{x.CustomerId,x.CreatedAt});e.HasIndex(x=>x.ErrandId).IsUnique();e.HasOne<Vendor>().WithMany().HasForeignKey(x=>x.VendorId).OnDelete(DeleteBehavior.Restrict);e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x=>x.CustomerId).OnDelete(DeleteBehavior.Restrict);e.HasOne<Errand>().WithMany().HasForeignKey(x=>x.ErrandId).OnDelete(DeleteBehavior.Restrict);e.OwnsMany(x=>x.Items,i=>{i.ToTable("VendorOrderItems","marketplace");i.WithOwner().HasForeignKey("OrderId");i.HasKey(x=>x.Id);i.Property(x=>x.ProductName).HasMaxLength(160);i.Property(x=>x.UnitPrice).HasPrecision(18,2);});});
        b.Entity<VendorPromotion>(e=>{e.ToTable("VendorPromotions","marketplace");e.HasKey(x=>x.Id);e.Property(x=>x.Title).HasMaxLength(160);e.Property(x=>x.Description).HasMaxLength(1000);e.Property(x=>x.PromotionalPrice).HasPrecision(18,2);e.Property(x=>x.Currency).HasMaxLength(3);e.HasIndex(x=>new{x.VendorId,x.IsActive,x.EndsAt});e.HasIndex(x=>new{x.ProductId,x.IsActive,x.StartsAt,x.EndsAt});e.HasOne<Vendor>().WithMany().HasForeignKey(x=>x.VendorId).OnDelete(DeleteBehavior.Restrict);e.HasOne<VendorProduct>().WithMany().HasForeignKey(x=>x.ProductId).OnDelete(DeleteBehavior.Cascade);});
        b.Entity<ProductWishlistItem>(e=>{e.ToTable("ProductWishlistItems","marketplace");e.HasKey(x=>x.Id);e.HasIndex(x=>new{x.CustomerId,x.ProductId}).IsUnique();e.HasIndex(x=>new{x.CustomerId,x.CreatedAt});e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x=>x.CustomerId).OnDelete(DeleteBehavior.Cascade);e.HasOne<VendorProduct>().WithMany().HasForeignKey(x=>x.ProductId).OnDelete(DeleteBehavior.Cascade);});
    }
}

public sealed class ReviewRepository(ErrandRunsDbContext db):IReviewRepository
{
    public Task<ErrandReview?> Find(Guid errandId,Guid reviewerId,CancellationToken ct)=>db.Reviews.SingleOrDefaultAsync(x=>x.ErrandId==errandId&&x.ReviewerId==reviewerId,ct);
    public async Task<IReadOnlyList<ReviewListItem>> ListForUser(Guid userId,int skip,int take,CancellationToken ct)
    {
        var query=db.Reviews.AsNoTracking().Where(review=>review.RevieweeId==userId)
            .Join(db.Users.AsNoTracking(),review=>review.ReviewerId,user=>user.Id,
                (review,user)=>new{Review=review,ReviewerName=user.DisplayName})
            .OrderByDescending(value=>value.Review.CreatedAt)
            .Skip(Math.Max(0,skip)).Take(Math.Clamp(take,1,100));
        return await query.Select(value=>new ReviewListItem(value.Review.Id,value.Review.ErrandId,
            value.Review.ReviewerId,value.ReviewerName,value.Review.Rating,
            value.Review.Comment==""?null:value.Review.Comment,value.Review.CreatedAt)).ToListAsync(ct);
    }
    public Task<int> CountForUser(Guid userId,CancellationToken ct)=>db.Reviews.CountAsync(x=>x.RevieweeId==userId,ct);
    public async Task<RatingSummary> RatingForUser(Guid userId,CancellationToken ct){var q=db.Reviews.Where(x=>x.RevieweeId==userId);var count=await q.CountAsync(ct);var average=count==0?0m:await q.AverageAsync(x=>(decimal)x.Rating,ct);return new(Math.Round(average,2),count);}
    public void Add(ErrandReview review)=>db.Reviews.Add(review);
    public Task Save(CancellationToken ct)=>db.SaveChangesAsync(ct);
}
public sealed class ErrandRepository(ErrandRunsDbContext db) : IErrandRepository
{
    public async Task Add(Errand value, CancellationToken ct) => await db.Errands.AddAsync(value, ct);
    public Task<Errand?> Find(Guid id, CancellationToken ct) => db.Errands.Include(x => x.Stops).Include(x => x.Items).SingleOrDefaultAsync(x => x.Id == id, ct);
    public async Task<IReadOnlyList<Errand>> ListForUser(Guid id, bool runner, bool? active, int skip, int take, CancellationToken ct) => await Filter(id, runner, active).AsNoTracking().Include(x => x.Stops).OrderByDescending(x => x.CreatedAt).Skip(skip).Take(Math.Min(take, 100)).ToListAsync(ct);
    public Task<int> CountForUser(Guid id, bool runner, bool? active, CancellationToken ct) => Filter(id, runner, active).CountAsync(ct);
    public async Task<IReadOnlyList<Errand>> SearchForCustomer(Guid customerId, string query, int skip, int take, CancellationToken ct) => await Search(customerId, query).AsNoTracking().Include(x => x.Stops).OrderByDescending(x => x.CreatedAt).Skip(skip).Take(Math.Min(take, 100)).ToListAsync(ct);
    public Task<int> CountSearchForCustomer(Guid customerId, string query, CancellationToken ct) => Search(customerId, query).CountAsync(ct);
    public async Task<IReadOnlyList<Errand>> ListAvailableOffers(int take, CancellationToken ct) =>
        await db.Errands.AsNoTracking().Include(x => x.Stops).Include(x => x.Items)
            .Where(x => x.Status == ErrandStatus.PaymentConfirmed && !x.RequiresManualAssignment && x.RunnerId == null && x.Stops.Count > 0)
            .OrderBy(x => x.ScheduledFor ?? x.CreatedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
    public async Task<IReadOnlyList<Errand>> ListAvailableOffers(decimal minLatitude,
        decimal maxLatitude, decimal minLongitude, decimal maxLongitude,
        int take, CancellationToken ct) =>
        await db.Errands.AsNoTracking().Include(x => x.Stops).Include(x => x.Items)
            .Where(x => x.Status == ErrandStatus.PaymentConfirmed && !x.RequiresManualAssignment && x.RunnerId == null &&
                x.Stops.Count > 0 && x.Stops.OrderBy(stop => stop.Sequence).First().Location.Latitude >= minLatitude &&
                x.Stops.OrderBy(stop => stop.Sequence).First().Location.Latitude <= maxLatitude &&
                x.Stops.OrderBy(stop => stop.Sequence).First().Location.Longitude >= minLongitude &&
                x.Stops.OrderBy(stop => stop.Sequence).First().Location.Longitude <= maxLongitude)
            .OrderBy(x => x.ScheduledFor ?? x.CreatedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
    public void Remove(Errand value) => db.Errands.Remove(value);
    public async Task<IReadOnlyList<Errand>> ListOffersForRunner(Guid runnerId, decimal minLatitude, decimal maxLatitude,
        decimal minLongitude, decimal maxLongitude, ErrandCategory? category, int take, CancellationToken ct) =>
        await db.Errands.AsNoTracking().Include(x => x.Stops)
            .Where(x => !db.RunnerDeclinedOffers.Any(d => d.RunnerId == runnerId && d.ErrandId == x.Id) &&
                ((x.Status == ErrandStatus.RunnerAssigned && x.RunnerId == runnerId && x.Stops.Any()) ||
                 (x.Status == ErrandStatus.PaymentConfirmed && !x.RequiresManualAssignment && x.RunnerId == null &&
                  (category == null || x.Category == category) &&
                  x.Stops.Any(stop => stop.Location.Latitude >= minLatitude && stop.Location.Latitude <= maxLatitude &&
                      stop.Location.Longitude >= minLongitude && stop.Location.Longitude <= maxLongitude &&
                      !x.Stops.Any(earlier => earlier.Sequence < stop.Sequence)))))
            .OrderByDescending(x => x.Status == ErrandStatus.RunnerAssigned).ThenBy(x => x.ScheduledFor ?? x.CreatedAt)
            .Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);
    public async Task<IReadOnlyList<Errand>> PendingAssignments(Guid runnerId, CancellationToken ct) =>
        await db.Errands.Where(x => x.RunnerId == runnerId && x.Status == ErrandStatus.RunnerAssigned).ToListAsync(ct);
    public Task<ErrandStatus?> StatusBeforeDispute(Guid errandId, CancellationToken ct) =>
        db.ErrandDisputes.Where(x => x.ErrandId == errandId && x.Status == ErrandDisputeStatus.Open)
            .Select(x => (ErrandStatus?)x.PreviousErrandStatus).SingleOrDefaultAsync(ct);
    public async Task Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        { throw new ConcurrencyConflictException("The resource was updated by another request."); }
    }
    private IQueryable<Errand> Filter(Guid id, bool runner, bool? active)
    {
        var query = db.Errands.Where(x => runner ? x.RunnerId == id : x.CustomerId == id);
        if (active is true) query = query.Where(x => x.Status != ErrandStatus.Completed && x.Status != ErrandStatus.Cancelled && x.Status != ErrandStatus.Failed);
        if (active is false) query = query.Where(x => x.Status == ErrandStatus.Completed || x.Status == ErrandStatus.Cancelled || x.Status == ErrandStatus.Failed);
        return query;
    }
    private IQueryable<Errand> Search(Guid customerId, string query)
    {
        var normalized = query.ToLower();
        return db.Errands.Where(x =>
            x.CustomerId == customerId &&
            (x.Title.ToLower().Contains(normalized) ||
             (x.PreferredProvider != null && x.PreferredProvider.ToLower().Contains(normalized)) ||
             (x.SpecialInstructions != null && x.SpecialInstructions.ToLower().Contains(normalized)) ||
             x.Stops.Any(stop => stop.Address.ToLower().Contains(normalized) ||
                 (stop.Instructions != null && stop.Instructions.ToLower().Contains(normalized))) ||
             x.Items.Any(item => item.Name.ToLower().Contains(normalized))));
    }
}
public sealed class RunnerVerificationRepository(ErrandRunsDbContext db) : IRunnerVerificationRepository
{
    public Task<RunnerVerification?> Find(Guid runnerId, CancellationToken ct) =>
        db.RunnerVerifications.SingleOrDefaultAsync(x => x.RunnerId == runnerId, ct);
    public async Task<IReadOnlyList<RunnerVerification>> Pending(int skip, int take, CancellationToken ct) =>
        await db.RunnerVerifications.AsNoTracking()
            .Where(x => x.Status == VerificationStatus.Submitted || x.Status == VerificationStatus.UnderReview)
            .OrderBy(x => x.SubmittedAt).Skip(skip).Take(Math.Clamp(take, 1, 100)).ToListAsync(ct);
    public Task<int> CountPending(CancellationToken ct) => db.RunnerVerifications.CountAsync(
        x => x.Status == VerificationStatus.Submitted || x.Status == VerificationStatus.UnderReview, ct);
    public void Add(RunnerVerification verification) => db.RunnerVerifications.Add(verification);
    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);
}
public sealed class RunnerRepository(ErrandRunsDbContext db) : IRunnerRepository
{
    public Task<RunnerProfile?> Find(Guid id, CancellationToken ct) => db.Runners.Include(x=>x.Specializations).SingleOrDefaultAsync(x => x.UserId == id, ct);
    public async Task<IReadOnlyList<RunnerProfile>> Available(CancellationToken ct) => await db.Runners.AsNoTracking().Include(x=>x.Specializations).Where(x => x.Status == RunnerStatus.Available).Take(50).ToListAsync(ct);
    private IQueryable<RunnerProfile> EligibleForErrand(Guid errandId) => db.Runners.AsNoTracking()
            .Where(runner => runner.Status == RunnerStatus.Available &&
                db.Users.Any(user => user.Id == runner.UserId && !user.IsDisabled) &&
                !db.RunnerDeclinedOffers.Any(decline => decline.RunnerId == runner.UserId && decline.ErrandId == errandId) &&
                !db.Errands.Any(errand => errand.RunnerId == runner.UserId &&
                    (errand.Status == ErrandStatus.RunnerAssigned || errand.Status == ErrandStatus.Disputed)));

    public Task<RunnerProfile?> FindEligibleForErrand(Guid errandId, Guid runnerId, CancellationToken ct) =>
        EligibleForErrand(errandId).SingleOrDefaultAsync(x => x.UserId == runnerId, ct);

    public async Task<IReadOnlyList<RunnerProfile>> ListEligibleForErrand(Guid errandId, int skip, int take, CancellationToken ct) =>
        await EligibleForErrand(errandId).Include(x => x.Specializations).OrderByDescending(x => x.Rating)
            .ThenByDescending(x => x.CompletedErrands).ThenBy(x => x.UserId).Skip(skip).Take(take).ToListAsync(ct);

    public Task<int> CountEligibleForErrand(Guid errandId, CancellationToken ct) => EligibleForErrand(errandId).CountAsync(ct);

    public Task<IReadOnlyList<RunnerProfile>> AvailableForErrand(Guid errandId, CancellationToken ct) =>
        ListEligibleForErrand(errandId, 0, 50, ct);

    public async Task<T> InAssignmentTransaction<T>(Func<Task<T>> work, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return await work();
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        try
        {
            var result = await work();
            await transaction.CommitAsync(ct);
            return result;
        }
        catch (Exception error) when (error is Microsoft.Data.SqlClient.SqlException { Number: 1205 } ||
            error is DbUpdateException { InnerException: Microsoft.Data.SqlClient.SqlException { Number: 1205 } })
        {
            throw new ConcurrencyConflictException("The errand or runner availability changed. Refresh and retry.");
        }
    }
    public async Task<IReadOnlyList<NearbyRunnerCandidate>> SearchNearby(decimal minLatitude,
        decimal maxLatitude, decimal minLongitude, decimal maxLongitude,
        DateTimeOffset locationFreshAfter, int take, CancellationToken ct) =>
        await db.Runners.AsNoTracking().Join(db.Users.AsNoTracking(), runner => runner.UserId,
                user => user.Id, (runner, user) => new { runner, user })
            .Where(value => value.runner.Status == RunnerStatus.Available && !value.user.IsDisabled &&
                value.runner.LocationUpdatedAt >= locationFreshAfter &&
                value.runner.CurrentLatitude >= minLatitude && value.runner.CurrentLatitude <= maxLatitude &&
                value.runner.CurrentLongitude >= minLongitude && value.runner.CurrentLongitude <= maxLongitude)
            .OrderByDescending(value => value.runner.Rating)
            .Take(Math.Clamp(take, 1, 1000))
            .Select(value => new NearbyRunnerCandidate(value.runner.UserId,
                value.user.DisplayName, value.runner.CurrentLatitude!.Value,
                value.runner.CurrentLongitude!.Value, value.runner.Rating,
                value.runner.CompletedErrands, value.runner.LocationUpdatedAt!.Value,
                value.user.ProfilePictureData != null,
                value.runner.Specializations.Select(x => x.Specialty).ToList()))
            .ToListAsync(ct);
    public async Task<IReadOnlySet<Guid>> DeclinedOfferIds(Guid runnerId, CancellationToken ct) =>
        (await db.RunnerDeclinedOffers.AsNoTracking().Where(x => x.RunnerId == runnerId)
            .Select(x => x.ErrandId).ToListAsync(ct)).ToHashSet();
    public Task<bool> HasDeclinedOffer(Guid runnerId, Guid errandId, CancellationToken ct) =>
        db.RunnerDeclinedOffers.AnyAsync(x => x.RunnerId == runnerId && x.ErrandId == errandId, ct);
    public void AddDeclinedOffer(RunnerDeclinedOffer decline) => db.RunnerDeclinedOffers.Add(decline);
    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);
}
public sealed class PaymentRepository(ErrandRunsDbContext db) : IPaymentRepository
{
    public Task<Payment?> Find(Guid paymentId, CancellationToken ct) =>
        db.Payments.SingleOrDefaultAsync(x => x.Id == paymentId, ct);
    public Task<Payment?> FindByReference(string providerReference, CancellationToken ct) =>
        db.Payments.SingleOrDefaultAsync(x => x.ProviderReference == providerReference, ct);
    public Task<Payment?> FindByIdempotencyKey(string idempotencyKey, CancellationToken ct) =>
        db.Payments.SingleOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, ct);
    public Task<Payment?> FindCurrentForErrand(Guid errandId, CancellationToken ct) =>
        db.Payments.OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(
            x => x.ErrandId == errandId &&
                (x.Status == PaymentStatus.Pending ||
                 x.Status == PaymentStatus.Authorized ||
                 x.Status == PaymentStatus.Confirmed), ct);
    public async Task Add(Payment payment, CancellationToken ct) =>
        await db.Payments.AddAsync(payment, ct);
    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);
}
public sealed class RunnerFinanceRepository(ErrandRunsDbContext db) : IRunnerFinanceRepository
{
    public Task<RunnerPayoutAccount?> GetPayoutAccount(Guid runnerId, CancellationToken ct) => db.RunnerPayoutAccounts.SingleOrDefaultAsync(x => x.RunnerId == runnerId, ct);
    public void AddPayoutAccount(RunnerPayoutAccount account) => db.RunnerPayoutAccounts.Add(account);
    public Task<bool> HasEarning(Guid errandId, CancellationToken ct) => db.RunnerLedger.AnyAsync(x => x.ErrandId == errandId, ct);
    public void AddLedgerEntry(RunnerLedgerEntry entry) => db.RunnerLedger.Add(entry);
    public async Task<decimal> Balance(Guid runnerId, string currency, CancellationToken ct)
    {
        var credits = await db.RunnerLedger.Where(x => x.RunnerId == runnerId && x.Currency == currency && (x.Type == RunnerLedgerEntryType.Earning || x.Type == RunnerLedgerEntryType.PayoutReversal)).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        var debits = await db.RunnerLedger.Where(x => x.RunnerId == runnerId && x.Currency == currency && x.Type == RunnerLedgerEntryType.Payout).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        return credits - debits;
    }
    public async Task<IReadOnlyList<RunnerLedgerEntry>> ListLedger(Guid runnerId, int skip, int take, CancellationToken ct) => await db.RunnerLedger.AsNoTracking().Where(x => x.RunnerId == runnerId).OrderByDescending(x => x.CreatedAt).Skip(skip).Take(Math.Min(take, 100)).ToListAsync(ct);
    public Task<int> CountLedger(Guid runnerId, CancellationToken ct) => db.RunnerLedger.CountAsync(x => x.RunnerId == runnerId, ct);
    public Task<RunnerPayout?> FindPayout(Guid runnerId, string idempotencyKey, CancellationToken ct) => db.RunnerPayouts.SingleOrDefaultAsync(x => x.RunnerId == runnerId && x.IdempotencyKey == idempotencyKey, ct);
    public Task<RunnerPayout?> FindPayoutByReference(string providerReference, CancellationToken ct) => db.RunnerPayouts.SingleOrDefaultAsync(x => x.ProviderReference == providerReference, ct);
    public Task<bool> HasLedgerEntry(Guid payoutId, RunnerLedgerEntryType type, CancellationToken ct) => db.RunnerLedger.AnyAsync(x => x.PayoutId == payoutId && x.Type == type, ct);
    public void AddPayout(RunnerPayout payout) => db.RunnerPayouts.Add(payout);
    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);
}
public sealed class SystemClock : IClock { public DateTimeOffset UtcNow => DateTimeOffset.UtcNow; }
public sealed class UserPreferenceRepository(ErrandRunsDbContext db) : IUserPreferenceRepository
{
    public Task<int> CountLocations(Guid userId, CancellationToken ct) => db.SavedLocations.CountAsync(x => x.UserId == userId, ct);
    public async Task<IReadOnlyList<SavedLocation>> ListLocations(Guid userId, CancellationToken ct) => await db.SavedLocations.Include(x => x.PreferredCategories).Where(x => x.UserId == userId).OrderByDescending(x => x.IsDefault).ThenByDescending(x => x.IsFavorite).ThenByDescending(x => x.UpdatedAt).ToListAsync(ct);
    public async Task<IReadOnlyList<SavedLocation>> ListLocations(Guid userId,int skip,int take,CancellationToken ct)=>await db.SavedLocations.AsNoTracking().Include(x=>x.PreferredCategories).Where(x=>x.UserId==userId).OrderByDescending(x=>x.IsDefault).ThenByDescending(x=>x.IsFavorite).ThenByDescending(x=>x.UpdatedAt).Skip(skip).Take(Math.Clamp(take,1,100)).ToListAsync(ct);
    public Task<SavedLocation?> FindLocation(Guid id, CancellationToken ct) => db.SavedLocations.Include(x => x.PreferredCategories).SingleOrDefaultAsync(x => x.Id == id, ct);
    public Task<SavedLocation?> FindDefaultLocation(Guid userId, CancellationToken ct) => db.SavedLocations.Include(x => x.PreferredCategories).SingleOrDefaultAsync(x => x.UserId == userId && x.IsDefault, ct);
    public void AddLocation(SavedLocation location) => db.SavedLocations.Add(location);
    public void RemoveLocation(SavedLocation location) => db.SavedLocations.Remove(location);
    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);
    public async Task SaveDefaultSwitch(Guid userId,Guid defaultLocationId,CancellationToken ct)
    {
        if(!db.Database.IsRelational()){await db.SaveChangesAsync(ct);return;}
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        await db.SavedLocations.Where(x=>x.UserId==userId&&x.Id!=defaultLocationId&&x.IsDefault).ExecuteUpdateAsync(setters=>setters.SetProperty(x=>x.IsDefault,false),ct);
        await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);
    }
}
public sealed class CommunicationRepository(ErrandRunsDbContext db):ICommunicationRepository
{
    // Client-generated GUIDs on new owned messages must be inserted, not inferred as existing rows.
    public void TrackNewMessage(ChatMessage message) => db.Entry(message).State = EntityState.Added;
    public async Task AddNotification(UserNotification value,CancellationToken ct)=>await db.Notifications.AddAsync(value,ct);
    public async Task<IReadOnlyList<UserNotification>> ListNotifications(Guid id, bool? unreadOnly, int skip, int take, CancellationToken ct) =>
        await NotificationInbox(id, unreadOnly).OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(skip).Take(Math.Min(take, 100)).ToListAsync(ct);

    public Task<int> CountNotifications(Guid id, bool? unreadOnly, CancellationToken ct) =>
        NotificationInbox(id, unreadOnly).CountAsync(ct);

    private IQueryable<UserNotification> NotificationInbox(Guid id, bool? unreadOnly)
    {
        var inbox = db.Notifications.AsNoTracking().Where(x => x.RecipientId == id);
        return unreadOnly is true ? inbox.Where(x => x.ReadAt == null) : inbox;
    }
    public Task<UserNotification?> FindNotification(Guid id,CancellationToken ct)=>db.Notifications.SingleOrDefaultAsync(x=>x.Id==id,ct);
    public Task<Conversation?> FindConversation(Guid id,CancellationToken ct)=>db.Conversations.Include(x=>x.Messages).SingleOrDefaultAsync(x=>x.Id==id,ct);
    public Task<Conversation?> FindConversationForErrand(Guid id,CancellationToken ct)=>db.Conversations.Include(x=>x.Messages).SingleOrDefaultAsync(x=>x.ErrandId==id,ct);
    public async Task AddConversation(Conversation value,CancellationToken ct)=>await db.Conversations.AddAsync(value,ct);
    public async Task<IReadOnlyList<Conversation>> ListConversations(Guid id,int skip,int take,CancellationToken ct)=>await db.Conversations.AsNoTracking().Include(x=>x.Messages).Where(x=>x.CustomerId==id||x.RunnerId==id).OrderByDescending(x=>x.CreatedAt).Skip(skip).Take(Math.Min(take,100)).ToListAsync(ct);
    public Task<int> CountConversations(Guid id,CancellationToken ct)=>db.Conversations.CountAsync(x=>x.CustomerId==id||x.RunnerId==id,ct);
    public async Task<IReadOnlyList<ConversationParticipantProfile>> GetConversationParticipants(IReadOnlyCollection<Guid> ids,CancellationToken ct)
    {
        var users=await db.Users.AsNoTracking().Where(x=>ids.Contains(x.Id)).Select(x=>new{x.Id,x.DisplayName,HasProfilePicture=x.ProfilePictureData!=null}).ToListAsync(ct);
        var runners=await db.Runners.AsNoTracking().Where(x=>ids.Contains(x.UserId)).ToDictionaryAsync(x=>x.UserId,ct);
        var ratings=await db.Reviews.AsNoTracking().Where(x=>ids.Contains(x.RevieweeId)).GroupBy(x=>x.RevieweeId).Select(x=>new{UserId=x.Key,Rating=x.Average(y=>(decimal)y.Rating),Count=x.Count()}).ToDictionaryAsync(x=>x.UserId,ct);
        return users.Select(x=>{ratings.TryGetValue(x.Id,out var a);return runners.TryGetValue(x.Id,out var r)?new ConversationParticipantProfile(x.Id,x.DisplayName,x.HasProfilePicture,r.Status,a is null?0:Math.Round(a.Rating,2),a?.Count??0,r.CompletedErrands):new ConversationParticipantProfile(x.Id,x.DisplayName,x.HasProfilePicture,null,a is null?0:Math.Round(a.Rating,2),a?.Count??0,null);}).ToList();
    }
    public Task<VoiceCallSession?> FindCall(Guid id,CancellationToken ct)=>db.VoiceCalls.SingleOrDefaultAsync(x=>x.Id==id,ct);
    public async Task AddCall(VoiceCallSession value,CancellationToken ct)=>await db.VoiceCalls.AddAsync(value,ct);
    public async Task Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConcurrencyConflictException("This conversation changed while your request was being saved. Retry using the same clientMessageId.");
        }
    }
}
