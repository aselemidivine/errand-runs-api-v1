using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Runners;
using ErrandRuns.Domain.Vendors;
using ErrandRuns.Infrastructure;
using ErrandRuns.Infrastructure.Identity;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

internal static class AdminManagementEndpoints
{
    private const string Prefix = "/api/v1/admin";
    private const long ImageRequestLimit = ProfilePictureValidator.MaximumFileBytes + 64 * 1024;
    // A small neutral PNG silhouette that the admin dashboard can display as an avatar.
    private static readonly byte[] DefaultAvatar = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAADAAAAAwCAMAAABg3Am1AAAABlBMVEXx9flkdIt+9HDVAAAAU0lEQVR42u3TMQ4AIAgEQff/n7axMzGsSoNezTQctPbzcBix81EBUlgAUlQA+Wv1TftbqvQ/GzUECFPs/FqAEyCFBSCFBSDFB4d7vdV0/vGF/qEDVDECkWBj9scAAAAASUVORK5CYII=");

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/users/{userId:guid}/profile-picture", async (Guid userId, HttpContext http,
            IAuthenticationService accounts, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var picture = await accounts.GetProfilePicture(userId, ct);
            if (picture is not null) return Image(http, picture.Data, picture.ContentType);
            if (!await db.Users.AnyAsync(user => user.Id == userId, ct)) return Results.NotFound();

            var logo = await db.Vendors.AsNoTracking()
                .Where(vendor => vendor.OwnerId == userId && vendor.LogoData != null && vendor.LogoContentType != null)
                .Select(vendor => new { Data = vendor.LogoData!, ContentType = vendor.LogoContentType! })
                .SingleOrDefaultAsync(ct);
            return logo is null ? Image(http, DefaultAvatar, "image/png") : Image(http, logo.Data, logo.ContentType);
        }).RequireAuthorization(AdminPermissions.UsersRead);

        var users = api.MapGroup("/users/{userId:guid}").RequireAuthorization(AdminPermissions.UsersManage);
        users.MapPut("", async (Guid userId, AdminUserUpdate request, HttpContext http, ICurrentUser current,
            UserManager<ApplicationUser> users, IdentityAuthenticationService accounts, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var user = await FindManagedUser(userId, current.UserId, users);
            if (request.IsDisabled is not null && userId == current.UserId)
                throw new UnauthorizedAccessException("Administrators cannot change their own account access here.");
            if (request.DisplayName is null && (request.IsDisabled is null || request.PhoneNumber is not null || request.Bio is not null))
                throw new ArgumentException("A display name is required when updating the profile.");

            var note = request.Reason is null ? null : Reason(request.Reason);
            UpdateAccount? profile = null;
            if (request.DisplayName is not null)
            {
                profile = new UpdateAccount(request.DisplayName, request.PhoneNumber, request.Bio);
                Audit(db, current, http, "user.update", "user", userId, "Updated account profile.");
            }
            if (request.IsDisabled is bool disabled && disabled != user.IsDisabled)
                Audit(db, current, http, disabled ? "user.disable" : "user.enable", "user", userId,
                    note ?? (disabled ? "Disabled account access and revoked sessions." : "Enabled account access."));

            var result = await accounts.UpdateManagedAccount(user, profile, request.IsDisabled, ct);
            return result.Succeeded ? Results.Ok(result.Account) : Results.ValidationProblem(result.Errors);
        }).Produces<AccountDetails>();
        users.MapDelete("", async (Guid userId, [FromBody] AdminActionReason request, HttpContext http, ICurrentUser current,
            UserManager<ApplicationUser> users, IdentityAuthenticationService accounts, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var reason = Reason(request.Reason);
            if (userId == current.UserId) throw new UnauthorizedAccessException("Administrators cannot delete their own account here.");
            var user = await FindManagedUser(userId, current.UserId, users);
            Audit(db, current, http, "user.delete", "user", userId, reason);
            await accounts.DeleteAccount(user, ct);
            return Results.NoContent();
        });
        users.MapPut("/profile-picture", UploadProfilePicture)
            .Accepts<AdminProfilePictureForm>("multipart/form-data");
        users.MapDelete("/profile-picture", async (Guid userId, HttpContext http, ICurrentUser current,
            UserManager<ApplicationUser> users, IAuthenticationService accounts, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            await FindManagedUser(userId, current.UserId, users);
            Audit(db, current, http, "user.profile-picture.delete", "user", userId, "Removed profile picture.");
            var result = await accounts.RemoveProfilePicture(userId, ct);
            return result.Succeeded ? Results.NoContent() : Results.ValidationProblem(result.Errors);
        });

        api.MapGet("/vendors", (bool? approved, bool? active, int? page, int? pageSize,
            ClaimsPrincipal actor, ErrandRunsDbContext db, CancellationToken ct) => ListVendors(approved, active, page, pageSize, actor, db, ct))
            .RequireAuthorization(AdminPermissions.VendorsRead);
        api.MapGet("/vendors/pending", (int? page, int? pageSize, ClaimsPrincipal actor, ErrandRunsDbContext db, CancellationToken ct) =>
            ListVendors(false, null, page, pageSize, actor, db, ct)).RequireAuthorization(AdminPermissions.VendorReview);

        var vendors = api.MapGroup("/vendors/{vendorId:guid}");
        vendors.MapPut("", async (Guid vendorId, UpdateVendor request, HttpContext http, ICurrentUser current,
            ErrandRunsDbContext db, IClock clock, CancellationToken ct) =>
        {
            var vendor = await FindVendor(vendorId, db, ct);
            if (!Enum.IsDefined(request.Type)) throw new ArgumentException("Invalid vendor type.");
            if (request.IsActive && !vendor.IsApproved)
                throw new DomainException("Approve the vendor before activating it.");
            vendor.Update(request.Name, request.Type, request.Address, request.Latitude, request.Longitude,
                request.IsActive, clock.UtcNow);
            Audit(db, current, http, "vendor.update", "vendor", vendorId, "Updated vendor profile and activity status.");
            await db.SaveChangesAsync(ct);
            return Results.Ok(DescribeVendor(vendor));
        }).RequireAuthorization(AdminPermissions.VendorsManage);
        vendors.MapDelete("", async (Guid vendorId, [FromBody] AdminActionReason request, HttpContext http,
            ICurrentUser current, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var reason = Reason(request.Reason);
            var vendor = await FindVendor(vendorId, db, ct);
            if (await db.VendorOrders.AnyAsync(x => x.VendorId == vendorId, ct))
                throw new DomainException("Vendors with order history must be deactivated to retain their records.");
            db.VendorPromotions.RemoveRange(await db.VendorPromotions.Where(x => x.VendorId == vendorId).ToListAsync(ct));
            db.VendorProducts.RemoveRange(await db.VendorProducts.Where(x => x.VendorId == vendorId).ToListAsync(ct));
            db.Vendors.Remove(vendor);
            Audit(db, current, http, "vendor.delete", "vendor", vendorId, reason);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AdminPermissions.VendorsManage);
        MapBrandImage(vendors, "logo", false);
        MapBrandImage(vendors, "banner", true);

        var runners = api.MapGroup("/runners").RequireAuthorization(AdminPermissions.RunnersRead);
        runners.MapGet("", ListRunners);
        runners.MapGet("/{runnerId:guid}/profile-picture", async (Guid runnerId, HttpContext http,
            ErrandRunsDbContext db, IAuthenticationService accounts, CancellationToken ct) =>
        {
            if (!await db.Runners.AnyAsync(x => x.UserId == runnerId, ct)) return Results.NotFound();
            var picture = await accounts.GetProfilePicture(runnerId, ct);
            return picture is null ? Results.NotFound() : Image(http, picture.Data, picture.ContentType);
        });

        var errands = api.MapGroup("/errands/{errandId:guid}").RequireAuthorization(AdminPermissions.ErrandsManage);
        errands.MapPut("", async (Guid errandId, CreateErrand request, HttpContext http, ICurrentUser current,
            ErrandRunsDbContext db, IErrandRepository repository, IPricingService pricing, IClock clock, CancellationToken ct) =>
        {
            var errand = await FindManagedErrand(errandId, db, ct);
            errand.EnsureCanDeleteUnpaid();
            if (await HasPaymentOrOrderHistory(db, errandId, ct))
                throw new DomainException("Errands with payment or marketplace order history must be retained.");
            if (!Enum.IsDefined(request.Category)) throw new ArgumentException("Invalid errand category.");
            ErrandService.ReplaceUnpaid(errand, request, pricing, clock.UtcNow);
            Audit(db, current, http, "errand.update", "errand", errandId, "Updated unpaid errand details and estimate.");
            await repository.Save(ct);
            return Results.Ok(new AdminErrand(errand.Id, errand.Title, errand.Category, errand.Status, errand.CustomerId,
                errand.RunnerId, errand.CreatedAt, errand.ScheduledFor, errand.Currency, errand.TotalEstimate, errand.Stops.Count));
        });
        errands.MapDelete("", async (Guid errandId, [FromBody] AdminActionReason request, HttpContext http,
            ICurrentUser current, ErrandRunsDbContext db, IErrandRepository repository, IClock clock, CancellationToken ct) =>
        {
            var reason = Reason(request.Reason);
            var errand = await FindManagedErrand(errandId, db, ct);
            if (errand.AdminArchivedAt is not null) return Results.NoContent();
            if (errand.Status != ErrandStatus.Cancelled) errand.EnsureCanDeleteUnpaid();

            if (await HasPaymentOrOrderHistory(db, errandId, ct) ||
                await db.ErrandDisputes.AnyAsync(x => x.ErrandId == errandId, ct) ||
                await db.RunnerLedger.AnyAsync(x => x.ErrandId == errandId, ct))
            {
                errand.ArchiveForAdmin(clock.UtcNow);
                Audit(db, current, http, "errand.archive", "errand", errandId, reason);
                await repository.Save(ct);
                return Results.NoContent();
            }
            repository.Remove(errand);
            Audit(db, current, http, "errand.delete", "errand", errandId, reason);
            await repository.Save(ct);
            return Results.NoContent();
        });
    }

    private static async Task<IResult> UploadProfilePicture(Guid userId, HttpContext http, ICurrentUser current,
        UserManager<ApplicationUser> users, ErrandRunsDbContext db, IClock clock, CancellationToken ct)
    {
        var user = await FindManagedUser(userId, current.UserId, users);
        var picture = await ReadImage(http, "profilePicture", ct);
        user.SetProfilePicture(picture.Data, picture.ContentType, clock.UtcNow);
        Audit(db, current, http, "user.profile-picture.upload", "user", userId, "Uploaded profile picture.");
        var result = await users.UpdateAsync(user);
        return result.Succeeded
            ? Results.Ok(new { ProfilePictureUrl = ProfilePictureUrl(user.Id), user.ProfilePictureUpdatedAt })
            : Results.ValidationProblem(result.Errors.GroupBy(x => x.Code)
                .ToDictionary(x => x.Key, x => x.Select(error => error.Description).ToArray()));
    }

    private static void MapBrandImage(RouteGroupBuilder vendors, string kind, bool banner)
    {
        vendors.MapGet($"/{kind}", async (Guid vendorId, HttpContext http, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var picture = await db.Vendors.AsNoTracking().Where(x => x.Id == vendorId)
                .Select(x => new VendorBrandImage((banner ? x.BannerData : x.LogoData)!,
                    (banner ? x.BannerContentType : x.LogoContentType)!)).SingleOrDefaultAsync(ct);
            return picture is { Data: not null, ContentType: not null }
                ? Image(http, picture.Data, picture.ContentType) : Results.NotFound();
        }).RequireAuthorization(AdminPermissions.VendorsRead);

        vendors.MapPut($"/{kind}", async (Guid vendorId, HttpContext http, ICurrentUser current,
            ErrandRunsDbContext db, IClock clock, CancellationToken ct) =>
        {
            var vendor = await FindVendor(vendorId, db, ct);
            var picture = await ReadImage(http, "image", ct);
            if (banner) vendor.SetBanner(picture.Data, picture.ContentType, clock.UtcNow);
            else vendor.SetLogo(picture.Data, picture.ContentType, clock.UtcNow);
            Audit(db, current, http, $"vendor.{kind}.upload", "vendor", vendorId, $"Uploaded vendor {kind}.");
            await db.SaveChangesAsync(ct);
            return Results.Ok(DescribeVendor(vendor));
        }).Accepts<AdminVendorImageForm>("multipart/form-data").RequireAuthorization(AdminPermissions.VendorsManage);

        vendors.MapDelete($"/{kind}", async (Guid vendorId, HttpContext http, ICurrentUser current,
            ErrandRunsDbContext db, IClock clock, CancellationToken ct) =>
        {
            var vendor = await FindVendor(vendorId, db, ct);
            if (banner) vendor.RemoveBanner(clock.UtcNow);
            else vendor.RemoveLogo(clock.UtcNow);
            Audit(db, current, http, $"vendor.{kind}.delete", "vendor", vendorId, $"Removed vendor {kind}.");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AdminPermissions.VendorsManage);
    }

    private static async Task<IResult> ListVendors(bool? approved, bool? active, int? page, int? pageSize,
        ClaimsPrincipal actor, ErrandRunsDbContext db, CancellationToken ct)
    {
        var (number, size, skip) = Pagination(page, pageSize);
        var query = db.Vendors.AsNoTracking();
        if (approved is not null) query = query.Where(x => x.IsApproved == approved.Value);
        if (active is not null) query = query.Where(x => x.IsActive == active.Value);
        var total = await query.CountAsync(ct);
        var vendors = await (from vendor in query
                             join owner in db.Users.AsNoTracking() on vendor.OwnerId equals owner.Id
                             orderby (owner.JoinedAt ?? vendor.CreatedAt) descending, vendor.Id
                             select new
                             {
                                 vendor.Id, vendor.OwnerId, vendor.Name, vendor.Type, vendor.Address, vendor.IsActive,
                                 vendor.IsApproved, vendor.CreatedAt, vendor.Latitude, vendor.Longitude,
                                 HasLogo = vendor.LogoData != null, HasBanner = vendor.BannerData != null,
                                 owner.JoinedAt, owner.JoinedAtIsEstimated
                             }).Skip(skip).Take(size).ToListAsync(ct);
        var ids = vendors.Select(x => x.Id).ToArray();
        var verification = await db.VendorVerifications.AsNoTracking().Where(x => ids.Contains(x.VendorId))
            .Select(x => new { x.VendorId, x.SubmissionId, x.Status, x.LegalBusinessName, x.RegistrationNumber,
                x.SubmittedAt, x.ReviewedAt, x.ReviewReason }).ToDictionaryAsync(x => x.VendorId, ct);
        var canReview = actor.HasClaim("permission", AdminPermissions.VendorReview);
        var items = vendors.Select(x =>
        {
            var submitted = verification.GetValueOrDefault(x.Id);
            return DescribeVendor(x.Id, x.OwnerId, x.Name, x.Type, x.Address, x.IsActive, x.IsApproved,
                x.CreatedAt, x.Latitude, x.Longitude, x.HasLogo, x.HasBanner) with
            {
                JoinedAt = x.JoinedAt ?? x.CreatedAt,
                JoinedAtIsEstimated = x.JoinedAt is null || x.JoinedAtIsEstimated,
                VerificationStatus = submitted?.Status ?? (x.IsApproved ? VendorVerificationStatus.Approved : null),
                Verification = canReview && submitted is not null
                    ? new(submitted.SubmissionId, submitted.LegalBusinessName, submitted.RegistrationNumber,
                        submitted.SubmittedAt, submitted.ReviewedAt, submitted.ReviewReason,
                        $"{Prefix}/vendor-verifications/{x.Id:D}/document/{submitted.SubmissionId:D}")
                    : null
            };
        }).ToArray();
        return Results.Ok(new AdminPage<AdminVendor>(items, number, size, total));
    }

    private static async Task<IResult> ListRunners(RunnerStatus? status, int? page, int? pageSize,
        ClaimsPrincipal actor, ErrandRunsDbContext db, CancellationToken ct)
    {
        var (number, size, skip) = Pagination(page, pageSize);
        var query = from runner in db.Runners.AsNoTracking()
                    join user in db.Users.AsNoTracking() on runner.UserId equals user.Id
                    select new { Runner = runner, User = user };
        if (status is not null) query = query.Where(x => x.Runner.Status == status.Value);
        var total = await query.CountAsync(ct);
        var runners = await query.OrderByDescending(x => x.User.JoinedAt).ThenBy(x => x.Runner.UserId).Skip(skip).Take(size)
            .Select(x => new { x.Runner.UserId, x.User.DisplayName, x.User.Email, x.User.PhoneNumber,
                x.Runner.Status, x.Runner.Rating, x.Runner.CompletedErrands, HasPicture = x.User.ProfilePictureData != null,
                x.User.JoinedAt, x.User.JoinedAtIsEstimated })
            .ToListAsync(ct);
        var ids = runners.Select(x => x.UserId).ToArray();
        var specialties = await LoadSpecialties(db, ids, ct);
        var verification = await db.RunnerVerifications.AsNoTracking().Where(x => ids.Contains(x.RunnerId))
            .Select(x => new { x.RunnerId, x.Status, x.GovernmentIdType, HasIdentity = x.IdentityDocumentKey != "",
                x.VehicleType, x.VehiclePlateNumber, x.VehicleMakeModel,
                HasOwnership = x.OwnershipDocumentKey != null && x.OwnershipDocumentKey != "",
                x.SubmittedAt, x.ReviewedAt, x.RejectionReason }).ToDictionaryAsync(x => x.RunnerId, ct);
        var canReview = actor.HasClaim("permission", AdminPermissions.RunnerReview);
        var items = runners.Select(x =>
        {
            var submitted = verification.GetValueOrDefault(x.UserId);
            var verificationStatus = submitted?.Status ?? (x.Status switch
            {
                RunnerStatus.PendingVerification => VerificationStatus.Submitted,
                RunnerStatus.Rejected => VerificationStatus.Rejected,
                RunnerStatus.Verified or RunnerStatus.Available or RunnerStatus.Unavailable or RunnerStatus.Busy => VerificationStatus.Approved,
                _ => VerificationStatus.Draft
            });
            return new AdminRunner(x.UserId, x.DisplayName, x.Email, x.PhoneNumber, x.Status, x.Rating, x.CompletedErrands,
                x.HasPicture ? $"{Prefix}/runners/{x.UserId:D}/profile-picture" : null,
                specialties[x.UserId].ToArray(), x.JoinedAt, x.JoinedAtIsEstimated, verificationStatus == VerificationStatus.Approved,
                verificationStatus, canReview && submitted is not null
                    ? new(submitted.GovernmentIdType, submitted.VehicleType, submitted.VehiclePlateNumber,
                        submitted.VehicleMakeModel, submitted.SubmittedAt, submitted.ReviewedAt, submitted.RejectionReason,
                        submitted.HasIdentity ? $"{Prefix}/runner-verifications/{x.UserId:D}/documents/identity" : null,
                        submitted.HasOwnership ? $"{Prefix}/runner-verifications/{x.UserId:D}/documents/ownership" : null)
                    : null);
        }).ToArray();
        return Results.Ok(new AdminPage<AdminRunner>(items, number, size, total));
    }

    internal static async Task<ILookup<Guid, RunnerSpecialty>> LoadSpecialties(ErrandRunsDbContext db, Guid[] userIds, CancellationToken ct)
    {
        var values = await db.Set<RunnerSpecialization>().AsNoTracking().Where(x => userIds.Contains(x.RunnerId))
            .OrderBy(x => x.Specialty).Select(x => new { x.RunnerId, x.Specialty }).ToListAsync(ct);
        return values.ToLookup(x => x.RunnerId, x => x.Specialty);
    }

    private static (int Number, int Size, int Skip) Pagination(int? page, int? pageSize)
    {
        var number = Math.Max(1, page ?? 1);
        var size = Math.Clamp(pageSize ?? 20, 1, 100);
        return (number, size, (int)Math.Min((long)(number - 1) * size, int.MaxValue));
    }

    private static async Task<ApplicationUser> FindManagedUser(Guid userId, Guid actorId, UserManager<ApplicationUser> users)
    {
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new KeyNotFoundException("Account was not found.");
        if (userId != actorId && (await users.GetRolesAsync(user)).Any(AdminPermissions.StaffRolePermissions.ContainsKey))
            throw new UnauthorizedAccessException("Staff accounts must manage their own profiles.");
        return user;
    }

    private static async Task<Vendor> FindVendor(Guid vendorId, ErrandRunsDbContext db, CancellationToken ct) =>
        await db.Vendors.SingleOrDefaultAsync(x => x.Id == vendorId, ct) ?? throw new KeyNotFoundException("Vendor was not found.");

    private static async Task<Errand> FindManagedErrand(Guid errandId, ErrandRunsDbContext db, CancellationToken ct) =>
        await db.Errands.Include(x => x.Stops).Include(x => x.Items).SingleOrDefaultAsync(x => x.Id == errandId, ct)
            ?? throw new KeyNotFoundException("Errand was not found.");

    private static async Task<bool> HasPaymentOrOrderHistory(ErrandRunsDbContext db, Guid errandId, CancellationToken ct) =>
        await db.Payments.AnyAsync(x => x.ErrandId == errandId, ct) ||
        await db.VendorOrders.AnyAsync(x => x.ErrandId == errandId, ct);

    internal static string ProfilePictureUrl(Guid userId) => $"{Prefix}/users/{userId:D}/profile-picture";

    internal static AdminVendor DescribeVendor(Vendor vendor) => DescribeVendor(vendor.Id, vendor.OwnerId, vendor.Name,
        vendor.Type, vendor.Address, vendor.IsActive, vendor.IsApproved, vendor.CreatedAt, vendor.Latitude, vendor.Longitude,
        vendor.LogoData is not null, vendor.BannerData is not null);

    private static AdminVendor DescribeVendor(Guid id, Guid ownerId, string name, VendorType type, string address,
        bool active, bool approved, DateTimeOffset createdAt, decimal latitude, decimal longitude, bool hasLogo, bool hasBanner) =>
        new(id, ownerId, name, type, address, active, approved, createdAt, latitude, longitude,
            hasLogo ? $"{Prefix}/vendors/{id:D}/logo" : null, hasBanner ? $"{Prefix}/vendors/{id:D}/banner" : null);

    private static async Task<ProfilePictureUpload> ReadImage(HttpContext http, string field, CancellationToken ct)
    {
        if (!http.Request.HasFormContentType) throw new BadHttpRequestException("Image upload requires multipart/form-data.");
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = Math.Min(limit.MaxRequestBodySize ?? ImageRequestLimit, ImageRequestLimit);
        IFormCollection form;
        try { form = await http.Request.ReadFormAsync(ct); }
        catch (InvalidDataException error) { throw new ArgumentException("Invalid multipart image upload.", error); }
        var file = form.Files.GetFile(field) ?? throw new ArgumentException($"An image file named {field} is required.");
        return await ProfilePictureValidator.Read(file, ct);
    }

    private static IResult Image(HttpContext http, byte[] data, string contentType)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.File(data, contentType);
    }

    private static string Reason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500)
            throw new ArgumentException("A reason of 1 to 500 characters is required.");
        return reason.Trim();
    }

    private static void Audit(ErrandRunsDbContext db, ICurrentUser current, HttpContext http,
        string action, string type, Guid id, string summary) =>
        AdminEndpoints.RecordAudit(db, current.UserId, action, type, id.ToString("D"), summary, http);
}

public sealed record AdminActionReason(string Reason);
public sealed record AdminUserUpdate(string? DisplayName = null, string? PhoneNumber = null,
    string? Bio = null, bool? IsDisabled = null, string? Reason = null);
public sealed record AdminRunner(Guid UserId, string DisplayName, string? Email, string? PhoneNumber,
    RunnerStatus Status, decimal Rating, int CompletedErrands, string? ProfilePictureUrl, IReadOnlyList<RunnerSpecialty> Specialties,
    DateTimeOffset? JoinedAt, bool JoinedAtIsEstimated, bool IsApproved, VerificationStatus VerificationStatus,
    AdminRunnerVerification? Verification);
public sealed record AdminRunnerVerification(GovernmentIdType? GovernmentIdType, RunnerVehicleType? VehicleType,
    string? VehiclePlateNumber, string? VehicleMakeModel, DateTimeOffset? SubmittedAt, DateTimeOffset? ReviewedAt,
    string? RejectionReason, string? IdentityDocumentUrl, string? OwnershipDocumentUrl);
public sealed record AdminVendorVerification(Guid SubmissionId, string LegalBusinessName, string RegistrationNumber,
    DateTimeOffset SubmittedAt, DateTimeOffset? ReviewedAt, string? ReviewReason, string DocumentUrl);
public sealed record AdminProfilePictureForm(IFormFile ProfilePicture);
public sealed record AdminVendorImageForm(IFormFile Image);
