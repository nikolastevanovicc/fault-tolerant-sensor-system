using Shared.Dtos;

namespace IngestionService.Services
{
    public interface IAlarmNotificationClient
    {
        Task SendAlarmAsync(
            AlarmNotificationDto alarm,
            CancellationToken cancellationToken);
    }
}
