using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Runners;
using ErrandRuns.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.Api;

internal static class AdminErrandDispatchEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var dispatch = api.MapGroup("/errands").RequireAuthorization(AdminPermissions.ErrandsDispatch);
        dispatch.MapPost("", async (AdminCreateErrand request, HttpContext http, ICurrentUser current,
            ErrandRunsDbContext db, ErrandService service, CancellationToken ct) =>
        {
            if (request.Errand is null) throw new ArgumentException("Errand details are required.");
            var customer = await db.Users.AnyAsync(user => user.Id == request.CustomerId && !user.IsDisabled &&
                db.UserRoles.Any(link => link.UserId == user.Id && db.Roles.Any(role => role.Id == link.RoleId && role.Name == "Customer")), ct);
            if (!customer) throw new KeyNotFoundException("Enabled customer account was not found.");
            var result = await service.CreateForAdmin(request.CustomerId, request.Errand,
                errand => Audit(db, http, current, errand.Id, "errand.create", "Created an errand on behalf of a customer."), ct);
            return Results.Created($"/api/v1/admin/errands/{result.Id:D}", result);
        }).WithSummary("Create an errand on behalf of a customer").Produces<ErrandSummary>(201);

        dispatch.MapGet("/{errandId:guid}/eligible-runners", async (Guid errandId, int? page, int? pageSize,
            ErrandRunsDbContext db, IErrandRepository errands, IRunnerRepository runners, CancellationToken ct) =>
        {
            var errand = await errands.Find(errandId, ct) ?? throw new KeyNotFoundException("Errand not found.");
            if (errand.RunnerId is not null || errand.Status is not (ErrandStatus.PendingPayment or ErrandStatus.PaymentConfirmed))
                throw new DomainException("This errand is no longer awaiting assignment.");
            var number = Math.Max(1, page ?? 1);
            var size = Math.Clamp(pageSize ?? 20, 1, 100);
            var skip = (int)Math.Min((long)(number - 1) * size, int.MaxValue);
            var total = await runners.CountEligibleForErrand(errandId, ct);
            var candidates = await runners.ListEligibleForErrand(errandId, skip, size, ct);
            var ids = candidates.Select(x => x.UserId).ToArray();
            var users = await db.Users.AsNoTracking().Where(x => ids.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.DisplayName, ct);
            var items = candidates.Where(x => users.ContainsKey(x.UserId)).Select(x => new AdminEligibleRunner(
                x.UserId, users[x.UserId], x.Status, x.Rating, x.CompletedErrands, x.LocationUpdatedAt,
                x.Specializations.Select(s => s.Specialty).ToArray())).ToArray();
            return Results.Ok(new AdminPage<AdminEligibleRunner>(items, number, size, total));
        }).WithSummary("List runners eligible to be offered this errand").Produces<AdminPage<AdminEligibleRunner>>();

        dispatch.MapPost("/{errandId:guid}/assign", async (Guid errandId, AdminAssignRunner request, HttpContext http,
            ICurrentUser current, ErrandRunsDbContext db, ErrandService service, CancellationToken ct) =>
        {
            if (request.RunnerId == Guid.Empty) throw new ArgumentException("A runner ID is required.");
            return Results.Ok(await service.AssignForAdmin(errandId, request.RunnerId,
                _ => Audit(db, http, current, errandId, "errand.assign", $"Offered the errand to runner {request.RunnerId:D}."), ct));
        }).WithSummary("Offer an unassigned paid errand to the selected runner").Produces<ErrandSummary>();

        dispatch.MapPost("/{errandId:guid}/payments/initialize", async (Guid errandId, InitializeErrandPayment request,
            HttpContext http, ICurrentUser current, ErrandRunsDbContext db, CustomerPaymentService service, CancellationToken ct) =>
        {
            var payment = await service.InitializeForAdmin(errandId, request, http.Request.Headers["Idempotency-Key"].ToString(), ct);
            Audit(db, http, current, errandId, "errand.payment.initialize", $"Opened checkout for payment {payment.Id:D}.");
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/admin/errands/{errandId:D}/payments", payment);
        }).WithSummary("Initialize hosted checkout on behalf of the errand customer").Produces<ErrandPaymentDetails>(201);

        dispatch.MapGet("/{errandId:guid}/payments", async (Guid errandId, CustomerPaymentService service, CancellationToken ct) =>
            Results.Ok(await service.GetCurrentForAdmin(errandId, ct)))
            .WithSummary("Get the current errand payment").Produces<ErrandPaymentDetails>();

        dispatch.MapPost("/{errandId:guid}/payments/{paymentId:guid}/verify", async (Guid errandId, Guid paymentId,
            HttpContext http, ICurrentUser current, ErrandRunsDbContext db, CustomerPaymentService service, CancellationToken ct) =>
        {
            var payment = await service.VerifyForAdmin(errandId, paymentId, ct);
            Audit(db, http, current, errandId, "errand.payment.verify", $"Verified payment {paymentId:D} with status {payment.Status}.");
            await db.SaveChangesAsync(ct);
            return Results.Ok(payment);
        }).WithSummary("Verify an errand payment with the payment provider").Produces<ErrandPaymentDetails>();
    }

    private static void Audit(ErrandRunsDbContext db, HttpContext http, ICurrentUser current, Guid errandId,
        string action, string summary) => AdminEndpoints.RecordAudit(db, current.UserId, action, "errand", errandId.ToString("D"), summary, http);
}

public sealed record AdminCreateErrand(Guid CustomerId, CreateErrand? Errand);
public sealed record AdminAssignRunner(Guid RunnerId);
public sealed record AdminEligibleRunner(Guid RunnerId, string DisplayName, RunnerStatus Status, decimal Rating,
    int CompletedErrands, DateTimeOffset? LocationUpdatedAt, IReadOnlyList<RunnerSpecialty> Specialties);
