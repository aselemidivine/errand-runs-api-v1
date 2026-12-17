using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Reviews;
using ErrandRuns.Infrastructure;
using ErrandRuns.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace ErrandRuns.UnitTests;

public sealed class ReviewRepositoryTests
{
    [Fact]
    public async Task Review_list_projects_reviewer_and_orders_by_entity_timestamp()
    {
        var options = new DbContextOptionsBuilder<ErrandRunsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var db = new ErrandRunsDbContext(options);
        var reviewer = new ApplicationUser("Chidi Reviewer", "reviewer@example.test");
        var reviewee = new ApplicationUser("Runner", "runner@example.test");
        var errand = new Errand(Guid.NewGuid(), reviewee.Id, "Test errand", ErrandCategory.Custom);
        var createdAt = DateTimeOffset.Parse("2026-12-15T12:00:00+00:00");
        db.Users.AddRange(reviewer, reviewee);
        db.Errands.Add(errand);
        db.Reviews.Add(new ErrandReview(Guid.NewGuid(), errand.Id, reviewer.Id,
            reviewee.Id, 5, "Great service", createdAt));
        await db.SaveChangesAsync();

        var rows = await new ReviewRepository(db).ListForUser(
            reviewee.Id, 0, 20, TestContext.Current.CancellationToken);

        var row = Assert.Single(rows);
        Assert.Equal("Chidi Reviewer", row.ReviewerDisplayName);
        Assert.Equal(createdAt, row.CreatedAt);
        Assert.Equal("Great service", row.Comment);
    }
}
