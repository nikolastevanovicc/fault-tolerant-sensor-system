using Shared.Enums;

namespace Persistence.Entities;

public sealed class AlarmEventEntity
{
    public int Id { get; set; }

    public required string SensorId { get; set; }

    public double Temperature { get; set; }

    public DateTimeOffset SensorTimestamp { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    public AlarmPriority AlarmPriority { get; set; }

    public long MessageId { get; set; }

    public bool NotificationAttempted { get; set; }

    public bool NotificationSucceeded { get; set; }

    public string? NotificationError { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
