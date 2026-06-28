using IngestionService.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Persistence;
using Shared.Dtos;

namespace IngestionService.Controllers;

[ApiController]
[Route("api/sensors")]
public sealed class SensorsController : ControllerBase
{
    private static readonly TimeSpan ManualBlockDuration = TimeSpan.FromSeconds(30);
    private readonly ILogger<SensorsController> _logger;
    private readonly ISensorStateStore _sensorStateStore;
    private readonly AppDbContext _dbContext;

    public SensorsController(
        ILogger<SensorsController> logger,
        ISensorStateStore sensorStateStore,
        AppDbContext dbContext)
    {
        _logger = logger;
        _sensorStateStore = sensorStateStore;
        _dbContext = dbContext;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyCollection<SensorStateDto>>> GetSensors(
        CancellationToken cancellationToken)
    {
        var cutoff = DateTimeOffset.UtcNow.AddSeconds(-10);
        var sensors = await _dbContext.SensorStates
            .AsNoTracking()
            .OrderBy(sensor => sensor.SensorId)
            .Select(sensor => new SensorStateDto
            {
                SensorId = sensor.SensorId,
                LastMessageTime = sensor.LastMessageTime,
                IsActive = sensor.LastMessageTime >= cutoff,
                Quality = sensor.Quality,
                BlockedUntil = sensor.BlockedUntil,
                LastMessageId = sensor.LastMessageId
            })
            .ToListAsync(cancellationToken);

        return Ok(sensors);
    }

    [HttpGet("active")]
    public async Task<ActionResult<IReadOnlyCollection<SensorStateDto>>> GetActiveSensors(
        CancellationToken cancellationToken)
    {
        var cutoff = DateTimeOffset.UtcNow.AddSeconds(-10);
        var sensors = await _dbContext.SensorStates
            .AsNoTracking()
            .Where(sensor => sensor.LastMessageTime >= cutoff)
            .OrderBy(sensor => sensor.SensorId)
            .Select(sensor => new SensorStateDto
            {
                SensorId = sensor.SensorId,
                LastMessageTime = sensor.LastMessageTime,
                IsActive = true,
                Quality = sensor.Quality,
                BlockedUntil = sensor.BlockedUntil,
                LastMessageId = sensor.LastMessageId
            })
            .ToListAsync(cancellationToken);

        return Ok(sensors);
    }

    [HttpPost("{sensorId}/block")]
    public async Task<ActionResult<SensorStateDto>> BlockSensor(
        string sensorId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sensorId))
        {
            return BadRequest("SensorId is required.");
        }

        var now = DateTimeOffset.UtcNow;
        var blockedUntil = now.Add(ManualBlockDuration);
        var entity = await _dbContext.SensorStates
            .SingleOrDefaultAsync(
                state => state.SensorId == sensorId,
                cancellationToken);

        if (entity is null)
        {
            return NotFound($"Sensor '{sensorId}' is not known.");
        }

        entity.BlockedUntil = blockedUntil;
        await _dbContext.SaveChangesAsync(cancellationToken);

        var memoryState = _sensorStateStore.Block(sensorId, now, ManualBlockDuration);
        if (memoryState is null)
        {
            _logger.LogInformation(
                "Manual block applied in database only because sensor is not present in memory. SensorId={SensorId}, BlockedUntil={BlockedUntil}",
                sensorId,
                blockedUntil);
        }
        else
        {
            _logger.LogInformation(
                "Manual block applied in database and memory. SensorId={SensorId}, BlockedUntil={BlockedUntil}",
                sensorId,
                blockedUntil);
        }

        var state = new SensorStateDto
        {
            SensorId = entity.SensorId,
            LastMessageTime = entity.LastMessageTime,
            IsActive = now - entity.LastMessageTime <= TimeSpan.FromSeconds(10),
            Quality = entity.Quality,
            BlockedUntil = entity.BlockedUntil,
            LastMessageId = entity.LastMessageId
        };

        return Ok(state);
    }
}
