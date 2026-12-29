using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Payments;
using ErrandRuns.Domain.Runners;

namespace ErrandRuns.UnitTests;

public sealed class RunnerJobTimestampTests
{
    [Fact]
    public async Task Job_list_returns_created_scheduled_and_last_stop_times()
    {
        var runnerId = Guid.NewGuid();
        var completedAt = DateTimeOffset.Parse("2026-12-15T11:45:00+00:00");
        var scheduledFor = DateTimeOffset.Parse("2026-12-15T12:00:00+00:00");
        var errand = new Errand(Guid.NewGuid(), Guid.NewGuid(), "Test run",
            ErrandCategory.Custom, scheduledFor);
        var stopId = Guid.NewGuid();
        errand.AddStop(new ErrandStop(stopId, 1, StopType.Task, "Lagos",
            new GeoPoint(6.5m, 3.4m), null));
        errand.RequestEstimate();
        errand.SetEstimate(new Money(1000), new Money(0));
        errand.ConfirmPayment();
        errand.BeginMatching();
        errand.AssignRunner(runnerId);
        errand.Accept(runnerId);
        errand.StartJourney(runnerId);
        errand.StartStop(runnerId, stopId);
        errand.CompleteStop(runnerId, stopId, completedAt);
        errand.ConfirmCompletionByRunner(runnerId);

        var service = new RunnerService(new EmptyRunners(), new ErrandRepository(errand),
            null!, new RunnerCompensationPolicy(80), new CurrentUser(runnerId), null!);
        var result = await service.Jobs(false, 1, 20, CancellationToken.None);

        var job = Assert.Single(result.Items);
        Assert.Equal(errand.CreatedAt, job.CreatedAt);
        Assert.Equal(scheduledFor, job.ScheduledFor);
        Assert.Equal(completedAt, job.LastStopCompletedAt);
    }

    private sealed class CurrentUser(Guid userId) : ICurrentUser
    {
        public Guid UserId { get; } = userId;
        public bool IsInRole(string role) => role == "Runner";
    }

    private sealed class EmptyRunners : IRunnerRepository
    {
        public Task<RunnerProfile?> Find(Guid id, CancellationToken ct) => Task.FromResult<RunnerProfile?>(null);
        public Task<IReadOnlyList<RunnerProfile>> Available(CancellationToken ct) => Task.FromResult<IReadOnlyList<RunnerProfile>>([]);
        public Task Save(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ErrandRepository(Errand errand) : IErrandRepository
    {
        public Task Add(Errand value, CancellationToken ct) => Task.CompletedTask;
        public Task<Errand?> Find(Guid id, CancellationToken ct) => Task.FromResult<Errand?>(id == errand.Id ? errand : null);
        public Task<IReadOnlyList<Errand>> ListForUser(Guid userId, bool runner, bool? active, int skip, int take, CancellationToken ct) => Task.FromResult<IReadOnlyList<Errand>>([errand]);
        public Task<int> CountForUser(Guid userId, bool runner, bool? active, CancellationToken ct) => Task.FromResult(1);
        public Task<IReadOnlyList<Errand>> SearchForCustomer(Guid customerId, string query, int skip, int take, CancellationToken ct) => Task.FromResult<IReadOnlyList<Errand>>([]);
        public Task<int> CountSearchForCustomer(Guid customerId, string query, CancellationToken ct) => Task.FromResult(0);
        public void Remove(Errand value) { }
        public Task Save(CancellationToken ct) => Task.CompletedTask;
    }
}
