using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Communications;
using ErrandRuns.Domain.Vendors;
using ErrandRuns.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

internal static class VendorVerificationEndpoints
{
    internal const string SubmissionTitle = "Vendor verification submitted";

    public static void MapVendor(RouteGroupBuilder vendorDashboard)
    {
        var verification = vendorDashboard.MapGroup("/verification");
        verification.MapGet("", async (ICurrentUser actor, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var entry = await Details(db.VendorVerifications, db.Vendors.Where(x => x.OwnerId == actor.UserId))
                .SingleOrDefaultAsync(ct)
                ?? throw new KeyNotFoundException("Vendor verification has not been submitted.");
            return Results.Ok(entry with { DocumentUrl = $"/api/v1/vendors/me/verification/document/{entry.SubmissionId:D}" });
        }).Produces<VendorVerificationDetails>();

        verification.MapPost("", async (HttpRequest request, ICurrentUser actor, ErrandRunsDbContext db,
            INotificationPublisher notifications, CancellationToken ct) =>
        {
            var vendor = await db.Vendors.SingleOrDefaultAsync(x => x.OwnerId == actor.UserId, ct)
                ?? throw new KeyNotFoundException("Create a vendor profile before submitting verification.");
            if (!request.HasFormContentType) throw new ArgumentException("Use multipart/form-data to submit verification.");
            var form = await request.ReadFormAsync(ct);
            var legalBusinessName = RequiredText(form["legalBusinessName"], 160, "legalBusinessName");
            var registrationNumber = RequiredText(form["registrationNumber"], 80, "registrationNumber");
            var document = await VerificationDocumentValidator.Read(form.Files.GetFile("document")
                ?? throw new ArgumentException("A business registration document is required.", "document"), ct);

            var entry = await db.VendorVerifications.SingleOrDefaultAsync(x => x.VendorId == vendor.Id, ct);
            if (entry is null)
            {
                entry = new VendorVerification(vendor.Id);
                db.VendorVerifications.Add(entry);
            }

            entry.Submit(legalBusinessName, registrationNumber, document.Data, document.ContentType, DateTimeOffset.UtcNow);
            try
            {
                await Publish(notifications, vendor.OwnerId, SubmissionTitle,
                    "We received your vendor verification and will notify you when it has been reviewed.", ct);
            }
            catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 })
            { throw new DomainException("A verification submission already exists. Reload its status."); }

            return Results.Created("/api/v1/vendors/me/verification", new VendorVerificationDetails(vendor.Id,
                vendor.OwnerId, vendor.Name, entry.SubmissionId, entry.Status, entry.LegalBusinessName,
                entry.RegistrationNumber, entry.SubmittedAt, entry.ReviewedAt, entry.ReviewReason,
                $"/api/v1/vendors/me/verification/document/{entry.SubmissionId:D}"));
        }).Accepts<IFormFile>("multipart/form-data").Produces<VendorVerificationDetails>(201);

        verification.MapGet("/document/{submissionId:guid}", (Guid submissionId, ICurrentUser actor, HttpContext http,
            ErrandRunsDbContext db, CancellationToken ct) => Document(
                from entry in db.VendorVerifications
                join vendor in db.Vendors on entry.VendorId equals vendor.Id
                where vendor.OwnerId == actor.UserId && entry.SubmissionId == submissionId
                select entry, http, ct));
    }

    public static void MapAdmin(RouteGroupBuilder api)
    {
        var queue = api.MapGroup("/vendor-verifications").RequireAuthorization(AdminPermissions.VendorReview);
        queue.MapGet("", async (VendorVerificationStatus? status, int? page, int? pageSize,
            ErrandRunsDbContext db, CancellationToken ct) =>
        {
            if (status is { } filter && !Enum.IsDefined(filter)) throw new ArgumentException("Invalid verification status.");
            var query = db.VendorVerifications.AsNoTracking();
            if (status is { } value) query = query.Where(x => x.Status == value);
            var number = Math.Max(1, page ?? 1);
            var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var skip = (int)Math.Min((long)(number - 1) * size, int.MaxValue);
            var total = await query.CountAsync(ct);
            var items = await Details(query, db.Vendors, (skip, size)).ToListAsync(ct);
            return Results.Ok(new AdminPage<VendorVerificationDetails>(items.Select(WithAdminDocument).ToArray(), number, size, total));
        }).Produces<AdminPage<VendorVerificationDetails>>();

        queue.MapGet("/{vendorId:guid}", async (Guid vendorId, ErrandRunsDbContext db, CancellationToken ct) =>
            Results.Ok(WithAdminDocument(await Details(db.VendorVerifications.Where(x => x.VendorId == vendorId), db.Vendors)
                .SingleOrDefaultAsync(ct)
                ?? throw new KeyNotFoundException("Vendor verification has not been submitted."))))
            .Produces<VendorVerificationDetails>();

        queue.MapGet("/{vendorId:guid}/document/{submissionId:guid}", (Guid vendorId, Guid submissionId,
            HttpContext http, ErrandRunsDbContext db, CancellationToken ct) => Document(
                db.VendorVerifications.Where(x => x.VendorId == vendorId && x.SubmissionId == submissionId), http, ct));
    }

    internal static async Task Publish(INotificationPublisher notifications, Guid ownerId, string title, string body,
        CancellationToken ct)
    {
        // The publisher uses the same scoped context to save the verification and inbox entry together.
        try { await notifications.Publish(ownerId, NotificationType.System, title, body, null, ct); }
        catch (DbUpdateConcurrencyException)
        { throw new DomainException("The vendor verification changed. Reload it before retrying."); }
    }

    internal static IQueryable<VendorVerificationDetails> Details(IQueryable<VendorVerification> entries,
        IQueryable<Vendor> vendors, (int Skip, int Size)? page = null)
    {
        var query = from entry in entries.AsNoTracking()
                    join vendor in vendors on entry.VendorId equals vendor.Id
                    select new { Entry = entry, Vendor = vendor };

        if (page is { } window)
            query = query.OrderByDescending(x => x.Entry.SubmittedAt).ThenBy(x => x.Entry.VendorId)
                .Skip(window.Skip).Take(window.Size);

        return query.Select(x => new VendorVerificationDetails(x.Vendor.Id, x.Vendor.OwnerId, x.Vendor.Name,
            x.Entry.SubmissionId, x.Entry.Status, x.Entry.LegalBusinessName, x.Entry.RegistrationNumber,
            x.Entry.SubmittedAt, x.Entry.ReviewedAt, x.Entry.ReviewReason, ""));
    }

    private static VendorVerificationDetails WithAdminDocument(VendorVerificationDetails entry) => entry with
    {
        DocumentUrl = $"/api/v1/admin/vendor-verifications/{entry.VendorId:D}/document/{entry.SubmissionId:D}"
    };

    private static async Task<IResult> Document(IQueryable<VendorVerification> query,
        HttpContext http, CancellationToken ct)
    {
        var document = await query.AsNoTracking().Select(x => new { x.Document, x.DocumentContentType })
            .SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException("Verification document was not found.");
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        var extension = document.DocumentContentType switch { "image/jpeg" => "jpg", "image/png" => "png", _ => "pdf" };
        return Results.File(document.Document, document.DocumentContentType, $"vendor-verification.{extension}");
    }

    private static string RequiredText(string? value, int maxLength, string field)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) || text.Length > maxLength
            ? throw new ArgumentException($"Enter between 1 and {maxLength} characters.", field)
            : text;
    }
}

public sealed record VendorVerificationDetails(Guid VendorId, Guid OwnerId, string VendorName, Guid SubmissionId,
    VendorVerificationStatus Status, string LegalBusinessName, string RegistrationNumber, DateTimeOffset SubmittedAt,
    DateTimeOffset? ReviewedAt, string? ReviewReason, string DocumentUrl);
