namespace ErrandRuns.Domain.Communications;

public enum AdminDispatchChannel { Email, Announcement }
public enum AdminDispatchStatus { Requested, Accepted, Unconfirmed, Published }

public sealed class AdminDispatch
{
    private AdminDispatch() { }

    public AdminDispatch(Guid id, Guid actorId, AdminDispatchChannel channel, string title, string body,
        string recipientUserIdsJson, int recipientCount, DateTimeOffset now)
    {
        Id = id;
        ActorId = actorId;
        Channel = channel;
        Title = title;
        Body = body;
        RecipientUserIdsJson = recipientUserIdsJson;
        RecipientCount = recipientCount;
        CreatedAt = UpdatedAt = now;
        Status = channel == AdminDispatchChannel.Email ? AdminDispatchStatus.Requested : AdminDispatchStatus.Published;
    }

    public Guid Id { get; private set; }
    public Guid ActorId { get; private set; }
    public AdminDispatchChannel Channel { get; private set; }
    public AdminDispatchStatus Status { get; private set; }
    public string? Title { get; private set; }
    public string? Body { get; private set; }
    public string? RecipientUserIdsJson { get; private set; }
    public int? RecipientCount { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void RecordEmailOutcome(bool accepted, DateTimeOffset now)
    {
        Status = accepted ? AdminDispatchStatus.Accepted : AdminDispatchStatus.Unconfirmed;
        UpdatedAt = now;
    }
}
