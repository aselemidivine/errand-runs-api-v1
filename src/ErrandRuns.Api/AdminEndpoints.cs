using System.Security.Claims;
using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Runners;
using ErrandRuns.Domain.Security;
using ErrandRuns.Domain.Vendors;
using ErrandRuns.Infrastructure;
using ErrandRuns.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

public static class AdminEndpoints
{
    public static void RecordAudit(ErrandRunsDbContext db, Guid actor, string action,
        string resourceType, string resourceId, string summary, HttpContext http) =>
        db.AdminAuditEvents.Add(new AdminAuditEvent(Guid.NewGuid(), actor, action, resourceType,
            resourceId, summary, ClientIpAddressResolver.Format(http.Connection.RemoteIpAddress), DateTimeOffset.UtcNow));

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/v1/admin").WithTags("Admin dashboard");
        AdminManagementEndpoints.Map(api);
        AdminNotificationEndpoints.Map(api);
        AdminCommunicationEndpoints.Map(api);
        AdminErrandDispatchEndpoints.Map(api);
        VendorVerificationEndpoints.MapAdmin(api);
        ErrandImageEndpoints.MapAdmin(api);

        api.MapGet("/overview", async (ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            var dayStart = now.UtcDateTime.Date;
            var payments = db.Payments.AsNoTracking()
                .Where(x => x.Status == ErrandRuns.Domain.Payments.PaymentStatus.Confirmed && x.CreatedAt >= now.AddDays(-30));
            // The EF InMemory provider cannot translate nested ComplexProperty members; keep
            // production aggregation in SQL and use client aggregation only in test stores.
            decimal revenue = 0m;
            if (await payments.AnyAsync(ct))
                revenue = db.Database.IsInMemory()
                    ? (await payments.ToListAsync(ct)).Sum(x => x.Amount.Amount)
                    : await payments.SumAsync(x => x.Amount.Amount, ct);
            return Results.Ok(new AdminOverview(
                await db.Users.CountAsync(ct),
                await db.Runners.CountAsync(ct),
                await db.Runners.CountAsync(x => x.Status == RunnerStatus.Available, ct),
                await db.Vendors.CountAsync(ct),
                await db.Vendors.CountAsync(x => !x.IsApproved, ct),
                await db.Errands.CountAsync(ct),
                await db.Errands.CountAsync(x => x.Status != ErrandStatus.Completed && x.Status != ErrandStatus.Cancelled && x.Status != ErrandStatus.Failed, ct),
                await db.ErrandDisputes.CountAsync(x => x.Status == ErrandDisputeStatus.Open, ct),
                await db.Errands.CountAsync(x => x.CreatedAt >= dayStart, ct),
                revenue, "NGN", now));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.DashboardRead));

        api.MapGet("/users", async (string? search, string? role, int? page, int? pageSize,
            ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var query = db.Users.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(x => x.DisplayName.Contains(term) || (x.Email != null && x.Email.Contains(term)) ||
                    (x.PhoneNumber != null && x.PhoneNumber.Contains(term)));
            }
            if (!string.IsNullOrWhiteSpace(role))
                query = query.Where(user => db.UserRoles.Join(db.Roles, link => link.RoleId, identityRole => identityRole.Id,
                        (link, identityRole) => new { link.UserId, identityRole.Name })
                    .Any(link => link.UserId == user.Id && link.Name == role));
            var p = Math.Max(1, page ?? 1); var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var total = await query.CountAsync(ct);
            var users = await query.OrderByDescending(x => x.JoinedAt).ThenBy(x => x.Id)
                .Skip((int)Math.Min((long)(p - 1) * size, int.MaxValue)).Take(size)
                .Select(x => new { x.Id, x.DisplayName, x.Email, x.PhoneNumber, x.EmailConfirmed,
                    x.PhoneNumberConfirmed, x.Bio, x.ProfilePictureUpdatedAt, x.TwoFactorEnabled,
                    x.SmsTwoFactorEnabled, x.PasswordChangedAt, x.IsDisabled, x.JoinedAt, x.JoinedAtIsEstimated })
                .ToListAsync(ct);
            var ids = users.Select(x => x.Id).ToArray();
            var specialties = await AdminManagementEndpoints.LoadSpecialties(db, ids, ct);
            var roles = await db.UserRoles.Where(x => ids.Contains(x.UserId))
                .Join(db.Roles, link => link.RoleId, identityRole => identityRole.Id,
                    (link, identityRole) => new { link.UserId, Role = identityRole.Name! }).ToListAsync(ct);
            var items = users.Select(user => new AdminUserDetails(user.Id, user.DisplayName, user.Email,
                user.PhoneNumber, user.Bio, user.ProfilePictureUpdatedAt, user.EmailConfirmed,
                user.PhoneNumberConfirmed, user.TwoFactorEnabled, user.SmsTwoFactorEnabled, user.PasswordChangedAt,
                roles.Where(x => x.UserId == user.Id).Select(x => x.Role).ToArray(),
                AdminManagementEndpoints.ProfilePictureUrl(user.Id), user.IsDisabled, specialties[user.Id].ToArray(),
                user.JoinedAt, user.JoinedAtIsEstimated)).ToArray();
            return Results.Ok(new AdminPage<AdminUserDetails>(items, p, size, total));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.UsersRead));

        api.MapGet("/errands", async (ErrandStatus? status, int? page, int? pageSize,
            ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var query = db.Errands.AsNoTracking().Where(x => x.AdminArchivedAt == null);
            if (status is not null) query = query.Where(x => x.Status == status);
            var p = Math.Max(1, page ?? 1); var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var total = await query.CountAsync(ct);
            var values = await query.OrderByDescending(x => x.CreatedAt).Skip((p - 1) * size).Take(size)
                .Select(x => new AdminErrand(x.Id, x.Title, x.Category, x.Status, x.CustomerId,
                    x.RunnerId, x.CreatedAt, x.ScheduledFor, x.Currency, x.MerchandiseEstimate + x.ServiceFee, x.Stops.Count,
                    db.Users.Where(user => user.Id == x.CustomerId).Select(user => user.DisplayName).FirstOrDefault()))
                .ToListAsync(ct);
            return Results.Ok(new AdminPage<AdminErrand>(values, p, size, total));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.ErrandsRead));

        api.MapGet("/errands/{errandId:guid}", async (Guid errandId, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var errand = await db.Errands.AsNoTracking().Include(x => x.Stops).Include(x => x.Items)
                .SingleOrDefaultAsync(x => x.Id == errandId && x.AdminArchivedAt == null, ct)
                ?? throw new KeyNotFoundException("Errand was not found.");
            var customer = await db.Users.AsNoTracking().Where(x => x.Id == errand.CustomerId)
                .Select(x => new AdminParticipant(x.Id, x.DisplayName, x.Email, x.PhoneNumber)).SingleOrDefaultAsync(ct);
            AdminParticipant? runner = null;
            if (errand.RunnerId is Guid runnerId)
                runner = await db.Users.AsNoTracking().Where(x => x.Id == runnerId)
                    .Select(x => new AdminParticipant(x.Id, x.DisplayName, x.Email, x.PhoneNumber)).SingleOrDefaultAsync(ct);
            var latestPayment = await db.Payments.AsNoTracking().Where(x => x.ErrandId == errandId)
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
            var payment = latestPayment is null ? null : new AdminPayment(latestPayment.Id, latestPayment.Status,
                latestPayment.Amount.Amount, latestPayment.Amount.Currency, latestPayment.Provider,
                latestPayment.ProviderReference, latestPayment.CreatedAt, latestPayment.UpdatedAt);
            var result = new AdminErrandDetail(errand.Id, errand.Title, errand.Category, errand.Status,
                errand.CreatedAt, errand.ScheduledFor, errand.CustomerId, customer, errand.RunnerId, runner,
                errand.Currency, errand.MerchandiseEstimate, errand.ServiceFee,
                errand.Stops.OrderBy(x => x.Sequence).Select(x => new AdminStop(x.Id, x.Sequence, x.Type,
                    x.Status, x.Address, x.Location.Latitude, x.Location.Longitude, x.CompletedAt)).ToArray(),
                errand.Items.Select(x => new AdminErrandItem(x.Name, x.Quantity, x.Unit, x.EstimatedUnitPrice)).ToArray(),
                payment, await ErrandImageEndpoints.List(db, errandId, ct));
            return Results.Ok(result);
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.ErrandsRead));

        api.MapPost("/errands/{errandId:guid}/cancel", async (Guid errandId, AdminCancelRequest request,
            ClaimsPrincipal principal, HttpContext http, ErrandRunsDbContext db,
            ErrandRuns.Application.IErrandRepository errands, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 500)
                throw new ArgumentException("A cancellation reason of 1 to 500 characters is required.", nameof(request.Reason));
            var errand = await db.Errands.Include(x => x.Stops).Include(x => x.Items)
                .SingleOrDefaultAsync(x => x.Id == errandId, ct) ?? throw new KeyNotFoundException("Errand was not found.");
            var confirmedPayments = await db.Payments.Where(x => x.ErrandId == errandId &&
                x.Status == ErrandRuns.Domain.Payments.PaymentStatus.Confirmed).ToListAsync(ct);
            if (confirmedPayments.Count > 0 && (request.PaymentDisposition != "ManualRefundCompleted" ||
                                     string.IsNullOrWhiteSpace(request.RefundReference)))
                throw new ErrandRuns.Domain.Common.DomainException(
                    "A confirmed payment must be refunded through the payment provider before cancellation. Provide PaymentDisposition=ManualRefundCompleted and the provider refund reference after completing the refund.");
            var before = errand.Status;
            var workStatus = before == ErrandStatus.Disputed ? await errands.StatusBeforeDispute(errandId, ct) : before;
            var now = DateTimeOffset.UtcNow;
            errand.CancelByAdministrator();
            foreach (var payment in confirmedPayments) payment.MarkRefunded(request.RefundReference!, now);
            if (errand.RunnerId is Guid runnerId && workStatus is { } status && Errand.IsAcceptedRunnerWork(status))
            {
                var runner = await db.Runners.SingleOrDefaultAsync(x => x.UserId == runnerId, ct);
                if (runner?.Status == RunnerStatus.Busy) runner.ReleaseAssignment();
            }
            var actor = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub")!);
            db.AdminAuditEvents.Add(new AdminAuditEvent(Guid.NewGuid(), actor, "errand.cancel", "errand",
                errandId.ToString("D"), $"{before} -> Cancelled. Reason: {request.Reason.Trim()}; refund: {request.RefundReference ?? "not applicable"}",
                ClientIpAddressResolver.Format(http.Connection.RemoteIpAddress), now));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new AdminErrand(errand.Id, errand.Title, errand.Category, errand.Status,
                errand.CustomerId, errand.RunnerId, errand.CreatedAt, errand.ScheduledFor,
                errand.Currency, errand.MerchandiseEstimate + errand.ServiceFee, errand.Stops.Count));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.ErrandsCancel));

        api.MapPost("/vendors/{vendorId:guid}/review", async (Guid vendorId, AdminVendorReview request,
            ClaimsPrincipal principal, HttpContext http, ErrandRunsDbContext db, INotificationPublisher notifications, CancellationToken ct) =>
        {
            if (request.Decision is not ("approve" or "reject"))
                throw new ArgumentException("Decision must be 'approve' or 'reject'.", nameof(request.Decision));
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 500)
                throw new ArgumentException("A review reason of 1 to 500 characters is required.", nameof(request.Reason));
            var vendor = await db.Vendors.SingleOrDefaultAsync(x => x.Id == vendorId, ct)
                ?? throw new KeyNotFoundException("Vendor was not found.");
            var verification = await db.VendorVerifications.SingleOrDefaultAsync(x => x.VendorId == vendorId, ct)
                ?? throw new DomainException("The vendor must submit verification details before review.");
            if (request.SubmissionId == Guid.Empty)
                throw new ArgumentException("The verification submission ID is required.", nameof(request.SubmissionId));
            var approved = request.Decision == "approve";
            var now = DateTimeOffset.UtcNow;
            verification.Review(request.SubmissionId, approved, request.Reason.Trim(), now);
            vendor.Review(approved, now);
            var actor = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub")!);
            db.AdminAuditEvents.Add(new AdminAuditEvent(Guid.NewGuid(), actor, $"vendor.{request.Decision}", "vendor",
                vendorId.ToString("D"), request.Reason.Trim(), ClientIpAddressResolver.Format(http.Connection.RemoteIpAddress), DateTimeOffset.UtcNow));
            await VendorVerificationEndpoints.Publish(notifications, vendor.OwnerId,
                approved ? "Vendor verification approved" : "Vendor verification needs attention",
                approved ? "Your vendor verification is complete and your store is active."
                    : "Your vendor verification was rejected. Open your verification page to see the reason and resubmit.", ct);
            return Results.Ok(AdminManagementEndpoints.DescribeVendor(vendor));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.VendorReview));

        api.MapPost("/errands/{errandId:guid}/disputes", async (Guid errandId, AdminOpenDispute request,
            ClaimsPrincipal principal, HttpContext http, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var errand = await db.Errands.SingleOrDefaultAsync(x => x.Id == errandId, ct)
                ?? throw new KeyNotFoundException("Errand was not found.");
            var previousStatus = errand.PlaceOnDisputeHold();
            var actor = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub")!);
            var now = DateTimeOffset.UtcNow;
            var dispute = new ErrandDispute(Guid.NewGuid(), errandId, actor, previousStatus, request.Reason, now);
            db.ErrandDisputes.Add(dispute);
            db.AdminAuditEvents.Add(new AdminAuditEvent(Guid.NewGuid(), actor, "dispute.open", "dispute",
                dispute.Id.ToString("D"), request.Reason, ClientIpAddressResolver.Format(http.Connection.RemoteIpAddress), now));
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/admin/disputes/{dispute.Id:D}",
                new AdminDisputeCase(dispute.Id, errandId, dispute.Status, dispute.Reason,
                    previousStatus, null, null, now, null, errand.Title));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.DisputesManage));

        api.MapGet("/disputes", async (ErrandDisputeStatus? status, int? page, int? pageSize,
            ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var p = Math.Max(1, page ?? 1); var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var query = db.ErrandDisputes.AsNoTracking().AsQueryable();
            if (status is not null) query = query.Where(x => x.Status == status);
            var total = await query.CountAsync(ct);
            var values = await query.OrderByDescending(x => x.OpenedAt).Skip((p - 1) * size).Take(size)
                .Select(x => new AdminDisputeCase(x.Id, x.ErrandId, x.Status, x.Reason,
                    x.PreviousErrandStatus, x.Outcome, x.Resolution, x.OpenedAt, x.ResolvedAt,
                    db.Errands.Where(errand => errand.Id == x.ErrandId).Select(errand => errand.Title).FirstOrDefault()))
                .ToListAsync(ct);
            return Results.Ok(new AdminPage<AdminDisputeCase>(values, p, size, total));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.DisputesManage));

        api.MapPost("/disputes/{disputeId:guid}/resolve", async (Guid disputeId, AdminDisputeResolution request,
            ClaimsPrincipal principal, HttpContext http, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Resolution) || request.Resolution.Trim().Length > 1000)
                throw new ArgumentException("A resolution note of 1 to 1000 characters is required.", nameof(request.Resolution));
            var dispute = await db.ErrandDisputes.SingleOrDefaultAsync(x => x.Id == disputeId, ct)
                ?? throw new KeyNotFoundException("Dispute was not found.");
            var errand = await db.Errands.SingleOrDefaultAsync(x => x.Id == dispute.ErrandId, ct)
                ?? throw new KeyNotFoundException("Errand was not found.");
            var confirmedPayments = request.Outcome == ErrandDisputeOutcome.CancelErrand
                ? await db.Payments.Where(x => x.ErrandId == errand.Id &&
                    x.Status == ErrandRuns.Domain.Payments.PaymentStatus.Confirmed).ToListAsync(ct)
                : [];
            if (confirmedPayments.Count > 0 && (request.PaymentDisposition != "ManualRefundCompleted" ||
                                     string.IsNullOrWhiteSpace(request.RefundReference)))
                throw new ErrandRuns.Domain.Common.DomainException(
                    "A confirmed payment must be refunded through the payment provider before cancelling this errand. Provide PaymentDisposition=ManualRefundCompleted and the provider refund reference after completing the refund.");
            var actor = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub")!);
            var now = DateTimeOffset.UtcNow;
            dispute.Resolve(actor, request.Outcome, request.Resolution, now);
            errand.ResolveDispute(dispute.PreviousErrandStatus, request.Outcome);
            foreach (var payment in confirmedPayments) payment.MarkRefunded(request.RefundReference!, now);
            if (errand.RunnerId is Guid assignedRunner)
            {
                var runner = await db.Runners.SingleOrDefaultAsync(x => x.UserId == assignedRunner, ct);
                if (request.Outcome == ErrandDisputeOutcome.CancelErrand &&
                    Errand.IsAcceptedRunnerWork(dispute.PreviousErrandStatus) && runner?.Status == RunnerStatus.Busy)
                    runner.ReleaseAssignment();
                if (errand.Status == ErrandStatus.RunnerAssigned && runner?.Status != RunnerStatus.Available)
                    errand.Decline(assignedRunner);
            }
            db.AdminAuditEvents.Add(new AdminAuditEvent(Guid.NewGuid(), actor, "dispute.resolve", "dispute",
                disputeId.ToString("D"), $"{request.Outcome}: {request.Resolution.Trim()}; refund: {request.RefundReference ?? "not applicable"}", ClientIpAddressResolver.Format(http.Connection.RemoteIpAddress), now));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new AdminDisputeCase(dispute.Id, dispute.ErrandId, dispute.Status,
                dispute.Reason, dispute.PreviousErrandStatus, dispute.Outcome, dispute.Resolution,
                dispute.OpenedAt, dispute.ResolvedAt, errand.Title));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.DisputesManage));

        api.MapGet("/staff/roles", () => Results.Ok(AdminPermissions.StaffRolePermissions
                .Select(x => new { role = x.Key, permissions = x.Value }).ToArray()))
            .RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.StaffManage));

        api.MapGet("/staff", async (int? page, int? pageSize, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var staffRoleNames = AdminPermissions.StaffRolePermissions.Keys.ToArray();
            var query = db.Users.AsNoTracking().Where(user => db.UserRoles.Join(db.Roles,
                    link => link.RoleId, identityRole => identityRole.Id,
                    (link, identityRole) => new { link.UserId, identityRole.Name })
                .Any(link => link.UserId == user.Id && staffRoleNames.Contains(link.Name!)));
            var p = Math.Max(1, page ?? 1); var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var total = await query.CountAsync(ct);
            var users = await query.OrderBy(x => x.DisplayName).Skip((p - 1) * size).Take(size)
                .Select(x => new { x.Id, x.DisplayName, x.Email, x.TwoFactorEnabled, x.SmsTwoFactorEnabled })
                .ToListAsync(ct);
            var ids = users.Select(x => x.Id).ToArray();
            var assigned = await db.UserRoles.Where(x => ids.Contains(x.UserId))
                .Join(db.Roles, link => link.RoleId, identityRole => identityRole.Id,
                    (link, identityRole) => new { link.UserId, Role = identityRole.Name! })
                .Where(x => staffRoleNames.Contains(x.Role)).ToListAsync(ct);
            return Results.Ok(new AdminPage<AdminStaffMember>(users.Select(user => new AdminStaffMember(
                user.Id, user.DisplayName, user.Email, user.TwoFactorEnabled, user.SmsTwoFactorEnabled,
                assigned.Where(x => x.UserId == user.Id).Select(x => x.Role).ToArray())).ToArray(), p, size, total));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.StaffManage));

        api.MapPut("/staff/{userId:guid}/roles", async (Guid userId, AdminStaffRoles request,
            ClaimsPrincipal principal, HttpContext http, UserManager<ApplicationUser> users,
            ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var wanted = (request.Roles ?? []).Distinct(StringComparer.Ordinal).ToArray();
            if (wanted.Any(x => !AdminPermissions.StaffRolePermissions.ContainsKey(x) || x == "Admin"))
                throw new ArgumentException("Only approved scoped staff roles can be assigned. The full Admin role cannot be assigned through this endpoint.", nameof(request.Roles));
            var user = await users.FindByIdAsync(userId.ToString()) ?? throw new KeyNotFoundException("Staff account was not found.");
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var before = (await users.GetRolesAsync(user)).Where(AdminPermissions.StaffRolePermissions.ContainsKey).ToArray();
            foreach (var role in before.Except(wanted))
            {
                var result = await users.RemoveFromRoleAsync(user, role);
                if (!result.Succeeded) throw new InvalidOperationException("Could not update staff roles.");
            }
            foreach (var role in wanted.Except(before))
            {
                var result = await users.AddToRoleAsync(user, role);
                if (!result.Succeeded) throw new InvalidOperationException("Could not update staff roles.");
            }
            var actor = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub")!);
            var now = DateTimeOffset.UtcNow;
            var activeSessions = await db.AccountSessions.Where(x => x.UserId == userId &&
                x.RevokedAt == null && x.ExpiresAt > now).ToListAsync(ct);
            foreach (var session in activeSessions) session.Revoke(now);
            db.AdminAuditEvents.Add(new AdminAuditEvent(Guid.NewGuid(), actor, "staff.roles.update", "user",
                userId.ToString("D"), $"Staff roles changed to: {string.Join(",", wanted)}; revoked sessions: {activeSessions.Count}", ClientIpAddressResolver.Format(http.Connection.RemoteIpAddress), now));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(new AdminStaffMember(user.Id, user.DisplayName, user.Email,
                user.TwoFactorEnabled, user.SmsTwoFactorEnabled, (await users.GetRolesAsync(user))
                .Where(AdminPermissions.StaffRolePermissions.ContainsKey).ToArray()));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.StaffManage));

        api.MapGet("/security/overview", async (ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            var staffIds = db.UserRoles.Join(db.Roles, link => link.RoleId, identityRole => identityRole.Id,
                    (link, identityRole) => new { link.UserId, identityRole.Name })
                .Where(x => AdminPermissions.StaffRolePermissions.Keys.Contains(x.Name!)).Select(x => x.UserId).Distinct();
            var staff = db.Users.Where(x => staffIds.Contains(x.Id));
            var total = await staff.CountAsync(ct);
            var secure = await staff.CountAsync(x => x.TwoFactorEnabled || x.SmsTwoFactorEnabled, ct);
            var sessions = await db.AccountSessions.CountAsync(x => x.RevokedAt == null && x.ExpiresAt > now && staffIds.Contains(x.UserId), ct);
            return Results.Ok(new AdminSecurityOverview(total, secure, sessions,
                total == 0 ? 0 : Math.Round(secure * 100m / total, 1), now));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.SecurityRead));

        api.MapGet("/settings", (IConfiguration configuration, IWebHostEnvironment environment) =>
            Results.Ok(new AdminPlatformSettings(environment.EnvironmentName,
                configuration.GetValue<bool>("ExternalServices:Paystack:Enabled"), "NGN", 100,
                configuration.GetValue<int?>("RunnerDiscovery:MaximumLocationAgeMinutes") ?? 5,
                configuration.GetValue<int?>("RunnerDiscovery:DefaultRadiusKm") ?? 25)))
            .RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.SecurityRead));

        api.MapPost("/staff/{userId:guid}/sessions/revoke", async (Guid userId, ClaimsPrincipal principal,
            HttpContext http, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sessions = await db.AccountSessions.Where(x => x.UserId == userId && x.RevokedAt == null && x.ExpiresAt > now).ToListAsync(ct);
            foreach (var session in sessions) session.Revoke(now);
            var actor = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub")!);
            db.AdminAuditEvents.Add(new AdminAuditEvent(Guid.NewGuid(), actor, "staff.sessions.revoke", "user",
                userId.ToString("D"), $"Revoked {sessions.Count} active staff sessions.",
                ClientIpAddressResolver.Format(http.Connection.RemoteIpAddress), now));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { userId, revokedSessions = sessions.Count, revokedAt = now });
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.SecurityRead)
            .RequireClaim("permission", AdminPermissions.StaffManage));

        api.MapGet("/audit", async (int? page, int? pageSize, ErrandRunsDbContext db, CancellationToken ct) =>
        {
            var p = Math.Max(1, page ?? 1); var size = Math.Clamp(pageSize ?? 50, 1, 100);
            var query = db.AdminAuditEvents.AsNoTracking(); var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(x => x.OccurredAt).Skip((p - 1) * size).Take(size)
                .Select(x => new AdminAuditRecord(x.Id, x.ActorId, x.Action, x.ResourceType,
                    x.ResourceId, x.Summary, x.IpAddress, x.OccurredAt)).ToListAsync(ct);
            return Results.Ok(new AdminPage<AdminAuditRecord>(items.Select(item => item with
            {
                IpAddress = ClientIpAddressResolver.FormatStored(item.IpAddress)
            }).ToArray(), p, size, total));
        }).RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.AuditRead));
    }
}

public sealed record AdminPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{ public int TotalPages => TotalCount == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize); }
public sealed record AdminOverview(int TotalUsers, int TotalRunners, int AvailableRunners, int TotalVendors,
    int InactiveVendors, int TotalErrands, int ActiveErrands, int DisputedErrands, int ErrandsToday,
    decimal ConfirmedPaymentVolume30Days, string Currency, DateTimeOffset GeneratedAt);
public sealed record AdminUserDetails(Guid Id, string DisplayName, string? Email, string? PhoneNumber,
    string? Bio, DateTimeOffset? ProfilePictureUpdatedAt, bool EmailConfirmed, bool PhoneNumberConfirmed,
    bool AuthenticatorMfaEnabled, bool SmsMfaEnabled,
    DateTimeOffset? PasswordChangedAt, IReadOnlyList<string> Roles, string ProfilePictureUrl, bool IsDisabled,
    IReadOnlyList<RunnerSpecialty> Specialties, DateTimeOffset? JoinedAt, bool JoinedAtIsEstimated);
public sealed record AdminErrand(Guid Id, string Title, ErrandCategory Category, ErrandStatus Status,
    Guid CustomerId, Guid? RunnerId, DateTimeOffset CreatedAt, DateTimeOffset? ScheduledFor,
    string Currency, decimal TotalEstimate, int StopCount, string? CustomerName = null);
public sealed record AdminParticipant(Guid Id, string DisplayName, string? Email, string? PhoneNumber);
public sealed record AdminPayment(Guid Id, ErrandRuns.Domain.Payments.PaymentStatus Status, decimal Amount,
    string Currency, string Provider, string ProviderReference, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record AdminStop(Guid Id, int Sequence, StopType Type, StopStatus Status, string Address,
    decimal Latitude, decimal Longitude, DateTimeOffset? CompletedAt);
public sealed record AdminErrandItem(string Name, int Quantity, string Unit, decimal? EstimatedUnitPrice);
public sealed record AdminErrandDetail(Guid Id, string Title, ErrandCategory Category, ErrandStatus Status,
    DateTimeOffset CreatedAt, DateTimeOffset? ScheduledFor, Guid CustomerId, AdminParticipant? Customer,
    Guid? RunnerId, AdminParticipant? Runner, string Currency, decimal MerchandiseEstimate, decimal ServiceFee,
    IReadOnlyList<AdminStop> Stops, IReadOnlyList<AdminErrandItem> Items, AdminPayment? Payment,
    IReadOnlyList<AdminErrandImage> Images);
public sealed record AdminCancelRequest(string Reason, string? PaymentDisposition = null, string? RefundReference = null);
public sealed record AdminVendor(Guid Id, Guid OwnerId, string Name, VendorType Type, string Address,
    bool IsActive, bool IsApproved, DateTimeOffset CreatedAt, decimal Latitude, decimal Longitude,
    string? LogoUrl, string? BannerUrl, DateTimeOffset? JoinedAt = null, bool JoinedAtIsEstimated = false,
    VendorVerificationStatus? VerificationStatus = null, AdminVendorVerification? Verification = null);
public sealed record AdminVendorReview(string Decision, string Reason, Guid SubmissionId);
public sealed record AdminOpenDispute(string Reason);
public sealed record AdminDisputeResolution(ErrandDisputeOutcome Outcome, string Resolution,
    string? PaymentDisposition = null, string? RefundReference = null);
public sealed record AdminDisputeCase(Guid Id, Guid ErrandId, ErrandDisputeStatus Status,
    string Reason, ErrandStatus PreviousErrandStatus, ErrandDisputeOutcome? Outcome,
    string? Resolution, DateTimeOffset OpenedAt, DateTimeOffset? ResolvedAt, string? ErrandTitle);
public sealed record AdminStaffMember(Guid Id, string DisplayName, string? Email, bool AuthenticatorMfaEnabled,
    bool SmsMfaEnabled, IReadOnlyList<string> Roles);
public sealed record AdminStaffRoles(IReadOnlyList<string>? Roles);
public sealed record AdminSecurityOverview(int StaffCount, int StaffWithMfa, int ActiveStaffSessions,
    decimal StaffMfaCoveragePercent, DateTimeOffset GeneratedAt);
public sealed record AdminPlatformSettings(string Environment, bool PaystackEnabled, string Currency,
    int MaximumPageSize, int RunnerLocationMaximumAgeMinutes, int DefaultRunnerSearchRadiusKm);
public sealed record AdminAuditRecord(Guid Id, Guid ActorId, string Action, string ResourceType,
    string ResourceId, string Summary, string? IpAddress, DateTimeOffset OccurredAt);
