using ErrandRuns.Domain.Common;

namespace ErrandRuns.Domain.Errands;

public enum ErrandDisputeStatus { Open, Resolved }
public enum ErrandDisputeOutcome { ResumeErrand, CancelErrand }

public sealed class ErrandDispute
{
    private ErrandDispute() { Reason = string.Empty; }

    public ErrandDispute(Guid id, Guid errandId, Guid openedBy, ErrandStatus previousErrandStatus,
        string reason, DateTimeOffset openedAt)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
            throw new DomainException("Dispute reason is required and cannot exceed 1000 characters.");
        Id = id; ErrandId = errandId; OpenedBy = openedBy; PreviousErrandStatus = previousErrandStatus;
        Reason = reason.Trim(); OpenedAt = openedAt; Status = ErrandDisputeStatus.Open;
    }

    public Guid Id { get; private set; }
    public Guid ErrandId { get; private set; }
    public Guid OpenedBy { get; private set; }
    public ErrandStatus PreviousErrandStatus { get; private set; }
    public string Reason { get; private set; }
    public ErrandDisputeStatus Status { get; private set; }
    public ErrandDisputeOutcome? Outcome { get; private set; }
    public string? Resolution { get; private set; }
    public Guid? ResolvedBy { get; private set; }
    public DateTimeOffset OpenedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }

    public void Resolve(Guid adminId, ErrandDisputeOutcome outcome, string resolution, DateTimeOffset now)
    {
        if (Status != ErrandDisputeStatus.Open) throw new DomainException("This dispute is already resolved.");
        if (string.IsNullOrWhiteSpace(resolution) || resolution.Trim().Length > 1000)
            throw new DomainException("Resolution is required and cannot exceed 1000 characters.");
        Status = ErrandDisputeStatus.Resolved; Outcome = outcome; Resolution = resolution.Trim();
        ResolvedBy = adminId; ResolvedAt = now;
    }
}
