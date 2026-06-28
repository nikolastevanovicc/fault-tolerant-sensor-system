using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Persistence;
using Shared.Dtos;
using Shared.Enums;

namespace IngestionService.Controllers;

[ApiController]
[Route("api/alarms")]
public sealed class AlarmsController : ControllerBase
{
    private const int DefaultHistoryMaxResults = 200;
    private const int MaximumHistoryMaxResults = 2000;

    private readonly AppDbContext _dbContext;

    public AlarmsController(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    [HttpGet("history")]
    public async Task<ActionResult<IReadOnlyCollection<AlarmEventHistoryDto>>> GetHistory(
        [FromQuery] string? sensorId,
        [FromQuery] AlarmPriority? priority,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int maxResults = DefaultHistoryMaxResults,
        CancellationToken cancellationToken = default)
    {
        var fromUtc = from?.ToUniversalTime();
        var toUtc = to?.ToUniversalTime();

        if (fromUtc > toUtc)
        {
            return BadRequest("'from' must be earlier than or equal to 'to'.");
        }

        maxResults = Math.Clamp(maxResults, 1, MaximumHistoryMaxResults);

        var query = _dbContext.AlarmEvents.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(sensorId))
        {
            query = query.Where(alarm => alarm.SensorId == sensorId);
        }

        if (priority.HasValue)
        {
            query = query.Where(alarm => alarm.AlarmPriority == priority.Value);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(alarm => alarm.ReceivedAt >= fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(alarm => alarm.ReceivedAt <= toUtc.Value);
        }

        var alarms = await query
            .OrderByDescending(alarm => alarm.ReceivedAt)
            .Take(maxResults)
            .Select(alarm => new AlarmEventHistoryDto
            {
                SensorId = alarm.SensorId,
                Temperature = alarm.Temperature,
                SensorTimestamp = alarm.SensorTimestamp,
                ReceivedAt = alarm.ReceivedAt,
                AlarmPriority = alarm.AlarmPriority,
                MessageId = alarm.MessageId,
                NotificationAttempted = alarm.NotificationAttempted,
                NotificationSucceeded = alarm.NotificationSucceeded,
                NotificationError = alarm.NotificationError,
                CreatedAt = alarm.CreatedAt
            })
            .ToListAsync(cancellationToken);

        return Ok(alarms);
    }
}
