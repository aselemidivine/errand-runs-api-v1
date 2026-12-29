using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Communications;
using ErrandRuns.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

internal static class AdminNotificationEndpoints
{
    private static readonly string[] ErrandTitles = ["Errand completed", "Errand cancelled"];
    private static readonly string[] PaymentTitles = ["Payment confirmed", "Payment not completed"];
    private static readonly string[] MarketplaceTitles = ["Marketplace order completed", "Marketplace order cancelled"];
    private static readonly string[] VerificationTitles =
    ["Verification submitted", "Verification under review", "Runner verification approved", "Runner verification needs attention"];

    public static void Map(RouteGroupBuilder api)
    {
        var notifications = api.MapGroup("/notifications").RequireAuthorization(AdminPermissions.NotificationsRead);
        notifications.MapGet("", async (AdminNotificationCategory? category, int? page, int? pageSize,
            ErrandRunsDbContext db, CancellationToken ct) =>
        {
            if (category is { } value && !Enum.IsDefined(value)) throw new ArgumentException("Invalid notification category.");
            var number = Math.Max(1, page ?? 1);
            var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var skip = (int)Math.Min((long)(number - 1) * size, int.MaxValue);
            var query = Feed(db);
            if (category is not null) query = query.Where(x => x.Category == category.Value);
            var count = await query.CountAsync(ct);
            var rows = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
                .Skip(skip).Take(size).ToListAsync(ct);
            return Results.Ok(new AdminPage<AdminNotification>(rows.Select(MapRow).ToArray(), number, size, count));
        }).WithSummary("List significant platform notifications").Produces<AdminPage<AdminNotification>>();

        notifications.MapGet("/{notificationId:guid}", async (Guid notificationId, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var row = await Feed(db).SingleOrDefaultAsync(x => x.Id == notificationId, ct)
                ?? throw new KeyNotFoundException("Admin notification was not found.");
            return Results.Ok(MapRow(row));
        }).WithSummary("Get a platform notification").Produces<AdminNotification>();
    }

    internal static IQueryable<FeedRow> Feed(ErrandRunsDbContext db)
    {
        // Match only established operational events. The admin payload contains no private notification bodies.
        var published = db.Notifications.AsNoTracking().Where(x =>
                (x.Type == NotificationType.ErrandUpdate && (ErrandTitles.Contains(x.Title) || MarketplaceTitles.Contains(x.Title))) ||
                (x.Type == NotificationType.Payment && PaymentTitles.Contains(x.Title)) ||
                (x.Type == NotificationType.System && (x.Title == "New marketplace order" || VerificationTitles.Contains(x.Title))))
            .Select(x => new FeedRow
            {
                Id = x.Id,
                Category = x.Type == NotificationType.Payment ? AdminNotificationCategory.Payment :
                    x.Type == NotificationType.ErrandUpdate && ErrandTitles.Contains(x.Title) ? AdminNotificationCategory.Errand :
                    x.Type == NotificationType.System && VerificationTitles.Contains(x.Title) ? AdminNotificationCategory.RunnerVerification :
                    AdminNotificationCategory.Marketplace,
                Title = x.Title, CreatedAt = x.CreatedAt,
                ResourceId = x.ErrandId ?? (x.Type == NotificationType.System && VerificationTitles.Contains(x.Title)
                    ? (Guid?)x.RecipientId : null),
                ErrandId = x.ErrandId, AuditResourceId = null
            });

        var vendorRegistrations = db.Vendors.AsNoTracking().Select(x => new FeedRow
        {
            Id = x.Id, Category = AdminNotificationCategory.Vendor, Title = "Vendor profile submitted",
            CreatedAt = x.CreatedAt, ResourceId = x.Id, ErrandId = null, AuditResourceId = null
        });

        var vendorSubmissions = from notification in db.Notifications.AsNoTracking()
                                join vendor in db.Vendors on notification.RecipientId equals vendor.OwnerId
                                where notification.Type == NotificationType.System &&
                                    notification.Title == VendorVerificationEndpoints.SubmissionTitle
                                select new FeedRow
                                {
                                    Id = notification.Id, Category = AdminNotificationCategory.Vendor,
                                    Title = notification.Title, CreatedAt = notification.CreatedAt,
                                    ResourceId = vendor.Id, ErrandId = null, AuditResourceId = null
                                };

        var administrativeActions = db.AdminAuditEvents.AsNoTracking()
            .Where(x => x.Action == "vendor.approve" || x.Action == "vendor.reject" || x.Action == "errand.cancel")
            .Select(x => new FeedRow
            {
                Id = x.Id, Category = x.Action == "errand.cancel" ? AdminNotificationCategory.Errand : AdminNotificationCategory.Vendor,
                Title = x.Action == "vendor.approve" ? "Vendor approved" : x.Action == "vendor.reject" ? "Vendor rejected" : "Errand cancelled by admin",
                CreatedAt = x.OccurredAt, ResourceId = null, ErrandId = null, AuditResourceId = x.ResourceId
            });

        var disputes = db.ErrandDisputes.AsNoTracking().Select(x => new FeedRow
        {
            Id = x.Id, Category = AdminNotificationCategory.Dispute,
            Title = x.ResolvedAt == null ? "Dispute opened" : "Dispute resolved",
            CreatedAt = x.ResolvedAt ?? x.OpenedAt, ResourceId = x.Id, ErrandId = x.ErrandId, AuditResourceId = null
        });

        return published.Concat(vendorRegistrations).Concat(vendorSubmissions).Concat(administrativeActions).Concat(disputes);
    }

    private static AdminNotification MapRow(FeedRow row)
    {
        var resourceId = row.ResourceId ?? (Guid.TryParse(row.AuditResourceId, out var id) ? id : (Guid?)null);
        var resourceType = row.Category switch
        {
            AdminNotificationCategory.RunnerVerification => "runner",
            AdminNotificationCategory.Vendor => "vendor",
            AdminNotificationCategory.Dispute => "dispute",
            _ => "errand"
        };
        return new AdminNotification(row.Id, row.Category, row.Title, row.CreatedAt, resourceType, resourceId,
            resourceType == "errand" ? resourceId : row.ErrandId);
    }

    internal sealed class FeedRow
    {
        public Guid Id { get; init; }
        public AdminNotificationCategory Category { get; init; }
        public required string Title { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public Guid? ResourceId { get; init; }
        public Guid? ErrandId { get; init; }
        public string? AuditResourceId { get; init; }
    }
}

public enum AdminNotificationCategory { Errand, Marketplace, Payment, RunnerVerification, Vendor, Dispute }
public sealed record AdminNotification(Guid Id, AdminNotificationCategory Category, string Title,
    DateTimeOffset CreatedAt, string ResourceType, Guid? ResourceId, Guid? ErrandId);
