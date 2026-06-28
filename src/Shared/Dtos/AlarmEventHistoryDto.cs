using Shared.Enums;

namespace Shared.Dtos;

public sealed record AlarmEventHistoryDto
{
    public required string SensorId { get; init; }

    public required double Temperature { get; init; }

    public required DateTimeOffset SensorTimestamp { get; init; }

    public required DateTimeOffset ReceivedAt { get; init; }

    public required AlarmPriority AlarmPriority { get; init; }

    public required long MessageId { get; init; }

    public required bool NotificationAttempted { get; init; }

    public required bool NotificationSucceeded { get; init; }

    public string? NotificationError { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}
