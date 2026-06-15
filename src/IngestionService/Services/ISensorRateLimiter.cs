namespace IngestionService.Services
{
    public interface ISensorRateLimiter
    {
        bool IsLimitExceeded(string sensorId, DateTimeOffset receivedAt);
    }
}
