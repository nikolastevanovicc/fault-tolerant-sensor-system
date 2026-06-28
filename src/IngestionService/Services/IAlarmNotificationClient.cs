using Shared.Dtos;

namespace IngestionService.Services
{
    public interface IAlarmNotificationClient
    {
        Task<AlarmNotificationResult> SendAlarmAsync(
            AlarmNotificationDto alarm,
            CancellationToken cancellationToken);
    }
}
