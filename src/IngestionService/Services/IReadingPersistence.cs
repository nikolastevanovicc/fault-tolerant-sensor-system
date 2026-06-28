using Shared.Dtos;
using Persistence.Entities;

namespace IngestionService.Services;

public interface IReadingPersistence
{
    Task SaveAcceptedReadingAsync(
        SensorReadingDto reading,
        SensorStateDto sensorState,
        DateTimeOffset receivedAt,
        AlarmEventEntity? alarmEvent,
        CancellationToken cancellationToken);

    Task SaveSensorStateAsync(
        SensorStateDto sensorState,
        CancellationToken cancellationToken);
}
