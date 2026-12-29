using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Vendors;

namespace ErrandRuns.UnitTests;

public sealed class AdminWorkflowTests
{
    [Fact]
    public void Vendor_must_be_approved_before_it_is_active()
    {
        var vendor = new Vendor(Guid.NewGuid(), Guid.NewGuid(), "Test store", VendorType.Grocery,
            "Lagos", 6.45m, 3.39m, DateTimeOffset.UtcNow);

        Assert.False(vendor.IsApproved);
        Assert.False(vendor.IsActive);

        vendor.Review(true, DateTimeOffset.UtcNow);

        Assert.True(vendor.IsApproved);
        Assert.True(vendor.IsActive);
        vendor.Review(false, DateTimeOffset.UtcNow);
        Assert.False(vendor.IsApproved);
        Assert.False(vendor.IsActive);
    }

    [Fact]
    public void Dispute_resume_restores_the_errand_state_and_close_is_auditable()
    {
        var now = DateTimeOffset.UtcNow;
        var errand = new Errand(Guid.NewGuid(), Guid.NewGuid(), "Test errand", ErrandCategory.Custom);
        var prior = errand.PlaceOnDisputeHold();
        var dispute = new ErrandDispute(Guid.NewGuid(), errand.Id, Guid.NewGuid(), prior,
            "Customer raised a policy concern", now);

        dispute.Resolve(Guid.NewGuid(), ErrandDisputeOutcome.ResumeErrand, "Reviewed and cleared.", now.AddMinutes(1));
        errand.ResolveDispute(dispute.PreviousErrandStatus, dispute.Outcome!.Value);

        Assert.Equal(ErrandDisputeStatus.Resolved, dispute.Status);
        Assert.Equal(ErrandStatus.Draft, errand.Status);
        Assert.Equal(ErrandDisputeOutcome.ResumeErrand, dispute.Outcome);
    }

    [Fact]
    public void Dispute_cancellation_sets_terminal_errand_status()
    {
        var now = DateTimeOffset.UtcNow;
        var errand = new Errand(Guid.NewGuid(), Guid.NewGuid(), "Test errand", ErrandCategory.Custom);
        var prior = errand.PlaceOnDisputeHold();
        var dispute = new ErrandDispute(Guid.NewGuid(), errand.Id, Guid.NewGuid(), prior, "Policy issue", now);

        dispute.Resolve(Guid.NewGuid(), ErrandDisputeOutcome.CancelErrand, "Violation confirmed.", now.AddMinutes(1));
        errand.ResolveDispute(dispute.PreviousErrandStatus, dispute.Outcome!.Value);

        Assert.Equal(ErrandStatus.Cancelled, errand.Status);
        Assert.Equal(ErrandDisputeStatus.Resolved, dispute.Status);
    }
}
