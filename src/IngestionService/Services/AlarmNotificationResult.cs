namespace IngestionService.Services;

public sealed record AlarmNotificationResult(
    bool Attempted,
    bool Succeeded,
    string? Error)
{
    public static AlarmNotificationResult Success { get; } = new(true, true, null);

    public static AlarmNotificationResult Failure(string error) => new(true, false, error);
}
