using System.Net.Mail;
using System.Text.Json;
using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Communications;
using ErrandRuns.Domain.Security;
using ErrandRuns.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

internal static class AdminCommunicationEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var communications = api.MapGroup("/communications").RequireAuthorization(AdminPermissions.CommunicationsSend);
        communications.MapGet("", async (AdminDispatchChannel? channel, AdminDispatchStatus? status, int? page,
            int? pageSize, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            if (channel is { } requestedChannel && !Enum.IsDefined(requestedChannel)) throw new ArgumentException("Invalid channel.");
            if (status is { } requestedStatus && !Enum.IsDefined(requestedStatus)) throw new ArgumentException("Invalid status.");
            var number = Math.Max(1, page ?? 1);
            var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var skip = (int)Math.Min((long)(number - 1) * size, int.MaxValue);
            var query = db.AdminDispatches.AsNoTracking();
            if (channel is not null) query = query.Where(x => x.Channel == channel.Value);
            if (status is not null) query = query.Where(x => x.Status == status.Value);
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
                .Skip(skip).Take(size).Select(x => new AdminDispatchSummary(x.Id, x.ActorId, x.Channel, x.Status,
                    x.Title, x.Body, x.RecipientCount, x.CreatedAt, x.UpdatedAt)).ToListAsync(ct);
            return Results.Ok(new AdminPage<AdminDispatchSummary>(items, number, size, total));
        }).WithSummary("List manually sent admin emails and announcements").Produces<AdminPage<AdminDispatchSummary>>();

        communications.MapGet("/{dispatchId:guid}", async (Guid dispatchId, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var entry = await db.AdminDispatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == dispatchId, ct)
                ?? throw new KeyNotFoundException("Communication record was not found.");
            var recipients = entry.RecipientUserIdsJson is null ? null : JsonSerializer.Deserialize<Guid[]>(entry.RecipientUserIdsJson);
            return Results.Ok(new AdminDispatchDetails(entry.Id, entry.ActorId, entry.Channel, entry.Status, entry.Title,
                entry.Body, entry.RecipientCount, recipients, entry.CreatedAt, entry.UpdatedAt));
        }).WithSummary("Get a manual communication record").Produces<AdminDispatchDetails>();

        communications.MapPost("/emails", async (AdminEmailRequest request, ICurrentUser actor, HttpContext http,
            ErrandRunsDbContext db, IAdminEmailSender sender, CancellationToken ct) =>
        {
            var subject = Text(request.Subject, 160, nameof(request.Subject));
            var body = Text(request.Body, 5000, nameof(request.Body));
            if (subject.Contains('\r') || subject.Contains('\n')) throw new ArgumentException("Subject must be a single line.", nameof(request.Subject));
            var recipients = await ResolveRecipients(db, request.DispatchId, request.RecipientUserIds, ct);
            if (!sender.IsEnabled) throw new ExternalServiceException("Email delivery is not configured.", statusCode: 503);
            var addresses = recipients.Select(x => x.Email).OfType<string>().Where(IsEmail).ToArray();
            if (addresses.Length != recipients.Count)
                throw new ArgumentException("Every selected account must have a valid email address.", nameof(request.RecipientUserIds));
            addresses = addresses.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            var dispatchId = request.DispatchId;
            var summary = $"Recipients: {addresses.Length}.";
            var entry = new AdminDispatch(dispatchId, actor.UserId, AdminDispatchChannel.Email, subject, body,
                JsonSerializer.Serialize(recipients.Select(x => x.Id)), addresses.Length, DateTimeOffset.UtcNow);
            db.AdminDispatches.Add(entry);
            StageDispatch(db, actor, http, dispatchId, "communication.email.requested", summary);
            await CommitDispatch(() => db.SaveChangesAsync(ct));
            try
            {
                await sender.Send(addresses, ErrandEmailTemplates.ServiceAnnouncement(subject, body), ct);
            }
            catch (Exception error) when (error is ExternalServiceException or OperationCanceledException)
            {
                entry.RecordEmailOutcome(false, DateTimeOffset.UtcNow);
                AdminEndpoints.RecordAudit(db, actor.UserId, "communication.email.unconfirmed", "communication",
                    dispatchId.ToString("D"), summary, http);
                await db.SaveChangesAsync(CancellationToken.None);
                throw;
            }

            entry.RecordEmailOutcome(true, DateTimeOffset.UtcNow);
            AdminEndpoints.RecordAudit(db, actor.UserId, "communication.email.accepted", "communication",
                dispatchId.ToString("D"), summary, http);
            await db.SaveChangesAsync(CancellationToken.None);
            return Results.Accepted(value: new AdminDispatchResult(dispatchId, addresses.Length, "Accepted"));
        }).WithSummary("Send a branded email to selected ErrandRuns users")
            .Produces<AdminDispatchResult>(StatusCodes.Status202Accepted);

        communications.MapPost("/announcements", async (AdminAnnouncementRequest request, ICurrentUser actor,
            HttpContext http, ErrandRunsDbContext db, INotificationPublisher notifications, CancellationToken ct) =>
        {
            var title = Text(request.Title, 160, nameof(request.Title));
            var body = Text(request.Body, 1000, nameof(request.Body));
            var recipients = await ResolveRecipients(db, request.DispatchId, request.RecipientUserIds, ct);
            db.AdminDispatches.Add(new AdminDispatch(request.DispatchId, actor.UserId, AdminDispatchChannel.Announcement,
                title, body, JsonSerializer.Serialize(recipients.Select(x => x.Id)), recipients.Count, DateTimeOffset.UtcNow));
            StageDispatch(db, actor, http, request.DispatchId, "communication.announcement.sent", $"Recipients: {recipients.Count}.");
            await CommitDispatch(() => notifications.PublishMany(recipients.Select(x => x.Id), NotificationType.Announcement,
                title, body, null, ct));
            return Results.Ok(new AdminDispatchResult(request.DispatchId, recipients.Count, "Published"));
        }).WithSummary("Publish an in-app announcement to selected users").Produces<AdminDispatchResult>();
    }

    private static async Task<List<CommunicationRecipient>> ResolveRecipients(ErrandRunsDbContext db, Guid dispatchId,
        IReadOnlyList<Guid>? recipientUserIds, CancellationToken ct)
    {
        if (dispatchId == Guid.Empty) throw new ArgumentException("A dispatch ID is required.", nameof(dispatchId));
        if (recipientUserIds is null || recipientUserIds.Count is < 1 or > 50 || recipientUserIds.Contains(Guid.Empty))
            throw new ArgumentException("Select between 1 and 50 valid user IDs.", nameof(recipientUserIds));
        if (await db.AdminAuditEvents.AnyAsync(x => x.Id == dispatchId, ct)) throw DuplicateDispatch();
        var ids = recipientUserIds.Distinct().ToArray();
        var recipients = await db.Users.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new CommunicationRecipient(x.Id, x.Email)).ToListAsync(ct);
        if (recipients.Count != ids.Length) throw new KeyNotFoundException("One or more selected accounts were not found.");
        return recipients;
    }

    private static bool IsEmail(string address) => MailAddress.TryCreate(address, out var parsed) &&
        string.Equals(address, parsed.Address, StringComparison.OrdinalIgnoreCase);

    private static string Text(string? value, int maximum, string field)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > maximum)
            throw new ArgumentException($"Enter between 1 and {maximum} characters.", field);
        return text;
    }

    private static void StageDispatch(ErrandRunsDbContext db, ICurrentUser actor, HttpContext http, Guid dispatchId,
        string action, string summary) => db.AdminAuditEvents.Add(new AdminAuditEvent(dispatchId, actor.UserId, action,
        "communication", dispatchId.ToString("D"), summary,
        ClientIpAddressResolver.Format(http.Connection.RemoteIpAddress), DateTimeOffset.UtcNow));

    private static async Task CommitDispatch(Func<Task> write)
    {
        try { await write(); }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 })
        { throw DuplicateDispatch(); }
    }

    private static DomainException DuplicateDispatch() => new("This dispatch ID has already been used. Check the audit log for its status.");

    private sealed record CommunicationRecipient(Guid Id, string? Email);
}

public sealed record AdminEmailRequest(Guid DispatchId, IReadOnlyList<Guid>? RecipientUserIds, string? Subject, string? Body);
public sealed record AdminAnnouncementRequest(Guid DispatchId, IReadOnlyList<Guid>? RecipientUserIds, string? Title, string? Body);
public sealed record AdminDispatchResult(Guid DispatchId, int RecipientCount, string Status);
public sealed record AdminDispatchSummary(Guid DispatchId, Guid ActorId, AdminDispatchChannel Channel,
    AdminDispatchStatus Status, string? Title, string? Body, int? RecipientCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record AdminDispatchDetails(Guid DispatchId, Guid ActorId, AdminDispatchChannel Channel,
    AdminDispatchStatus Status, string? Title, string? Body, int? RecipientCount, IReadOnlyList<Guid>? RecipientUserIds,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
