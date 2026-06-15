using Shared.Dtos;
using System.Net.Http.Json;

namespace IngestionService.Services
{
    public sealed class HttpAlarmNotificationClient : IAlarmNotificationClient
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<HttpAlarmNotificationClient> _logger;

        public HttpAlarmNotificationClient(
            HttpClient httpClient,
            ILogger<HttpAlarmNotificationClient> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task SendAlarmAsync(
            AlarmNotificationDto alarm,
            CancellationToken cancellationToken)
        {
            try
            {
                var response = await _httpClient.PostAsJsonAsync(
                    "api/notifications/alarm",
                    alarm,
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "NotificationService returned status code {StatusCode} for alarm SensorId={SensorId}, MessageId={MessageId}",
                        (int)response.StatusCode,
                        alarm.SensorId,
                        alarm.MessageId);
                }
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to send alarm notification. NotificationService is not available. SensorId={SensorId}, MessageId={MessageId}",
                    alarm.SensorId,
                    alarm.MessageId);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex,
                    "Timeout while sending alarm notification. SensorId={SensorId}, MessageId={MessageId}",
                    alarm.SensorId,
                    alarm.MessageId);
            }
        }
    }
}
