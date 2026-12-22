namespace ErrandRuns.Domain.Security;

/// <summary>Append-only record of privileged administrative actions.</summary>
public sealed class AdminAuditEvent
{
    private AdminAuditEvent() { Action = ResourceType = ResourceId = Summary = ""; }

    public AdminAuditEvent(Guid id, Guid actorId, string action, string resourceType,
        string resourceId, string summary, string? ipAddress, DateTimeOffset occurredAt)
    {
        Id = id;
        ActorId = actorId;
        Action = Required(action, 100, nameof(action));
        ResourceType = Required(resourceType, 80, nameof(resourceType));
        ResourceId = Required(resourceId, 120, nameof(resourceId));
        Summary = Required(summary, 1000, nameof(summary));
        IpAddress = string.IsNullOrWhiteSpace(ipAddress) ? null : ipAddress[..Math.Min(ipAddress.Length, 64)];
        OccurredAt = occurredAt;
    }

    public Guid Id { get; private set; }
    public Guid ActorId { get; private set; }
    public string Action { get; private set; }
    public string ResourceType { get; private set; }
    public string ResourceId { get; private set; }
    public string Summary { get; private set; }
    public string? IpAddress { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }

    private static string Required(string value, int max, string field) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Length > max
            ? throw new ArgumentException($"{field} is required and must be at most {max} characters.")
            : value.Trim();
}
