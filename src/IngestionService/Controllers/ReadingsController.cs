using IngestionService.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Persistence;
using Persistence.Entities;
using Shared.Dtos;
using Shared.Enums;
using System.Text.Json;
using Shared.Security;
namespace IngestionService.Controllers;

[ApiController]
[Route("api/readings")]
public sealed class ReadingsController : ControllerBase
{
    private const int DefaultHistoryMaxResults = 500;
    private const int MaximumHistoryMaxResults = 5000;
    private readonly ILogger<ReadingsController> _logger;
    private readonly ISensorStateStore _sensorStateStore;
    private readonly IReadingPersistence _readingPersistence;
    private readonly AlarmConsoleWriter _alarmConsoleWriter;
    private readonly AppDbContext _dbContext;
    private readonly IAlarmNotificationClient _alarmNotificationClient;
    private readonly ISensorRateLimiter _sensorRateLimiter;
    private readonly IConfiguration _configuration;

    public ReadingsController(
        ILogger<ReadingsController> logger,
        ISensorStateStore sensorStateStore,
        IReadingPersistence readingPersistence,
        AlarmConsoleWriter alarmConsoleWriter,
        AppDbContext dbContext,
        IAlarmNotificationClient alarmNotificationClient,
        ISensorRateLimiter sensorRateLimiter,
        IConfiguration configuration)
    {
        _logger = logger;
        _sensorStateStore = sensorStateStore;
        _readingPersistence = readingPersistence;
        _alarmConsoleWriter = alarmConsoleWriter;
        _dbContext = dbContext;
        _alarmNotificationClient = alarmNotificationClient;
        _sensorRateLimiter = sensorRateLimiter;
        _configuration = configuration;
    }

    private static readonly TimeSpan MaxMessageAge = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxFutureSkew = TimeSpan.FromSeconds(5);

    [HttpGet("history")]
    public async Task<ActionResult<IReadOnlyCollection<SensorReadingHistoryDto>>> GetHistory(
        [FromQuery] string? sensorId,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] bool includeConsensus = false,
        [FromQuery] int maxResults = DefaultHistoryMaxResults,
        CancellationToken cancellationToken = default)
    {
        var fromUtc = from?.ToUniversalTime();
        var toUtc = to?.ToUniversalTime();

        if (maxResults < 1)
        {
            return BadRequest("maxResults must be at least 1.");
        }

        if (fromUtc > toUtc)
        {
            return BadRequest("'from' must be earlier than or equal to 'to'.");
        }

        maxResults = Math.Min(maxResults, MaximumHistoryMaxResults);

        var query = _dbContext.SensorReadings.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(sensorId))
        {
            query = query.Where(reading => reading.SensorId == sensorId);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(reading => reading.Timestamp >= fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(reading => reading.Timestamp <= toUtc.Value);
        }

        if (!includeConsensus)
        {
            query = query.Where(reading => !reading.IsConsensusValue);
        }

        var readings = await query
            .OrderByDescending(reading => reading.Timestamp)
            .Take(maxResults)
            .Select(reading => new SensorReadingHistoryDto
            {
                SensorId = reading.SensorId,
                Temperature = reading.Temperature,
                Timestamp = reading.Timestamp,
                ReceivedAt = reading.ReceivedAt,
                Quality = reading.Quality,
                AlarmPriority = reading.AlarmPriority,
                MessageId = reading.MessageId,
                IsConsensusValue = reading.IsConsensusValue
            })
            .ToListAsync(cancellationToken);

        return Ok(readings);
    }

    [HttpPost]
    public async Task<ActionResult<IngestReadingResponseDto>> PostReading(
        [FromBody] SecureSensorReadingRequestDto request,
        CancellationToken cancellationToken)
    {
        var reading = await DecryptAndValidateSecureRequestAsync(
        request,
        cancellationToken);

        if (reading is null)
        {
            return BadRequest(new IngestReadingResponseDto
            {
                SensorId = request.SensorId,
                MessageId = 0,
                Accepted = false,
                Message = "Invalid encrypted or signed sensor reading."
            });
        }
        var validationError = Validate(reading);
        if (validationError is not null)
        {
            return BadRequest(new IngestReadingResponseDto
            {
                SensorId = reading?.SensorId ?? string.Empty,
                MessageId = reading?.MessageId ?? 0,
                Accepted = false,
                Message = validationError
            });
        }

        var receivedAt = DateTimeOffset.UtcNow;
        var existingState = await GetStateForReplayCheckAsync(
            reading.SensorId,
            receivedAt,
            cancellationToken);
        if (existingState?.BlockedUntil is not null && existingState.BlockedUntil > receivedAt)
        {
            _logger.LogWarning(
                "Blocked sensor reading rejected. SensorId={SensorId}, MessageId={MessageId}, BlockedUntil={BlockedUntil}",
                reading.SensorId,
                reading.MessageId,
                existingState.BlockedUntil);

            return StatusCode(StatusCodes.Status423Locked, new IngestReadingResponseDto
            {
                SensorId = reading.SensorId,
                MessageId = reading.MessageId,
                Accepted = false,
                Message = $"Sensor is blocked until {existingState.BlockedUntil:O}."
            });
        }

        if (_sensorRateLimiter.IsLimitExceeded(reading.SensorId, receivedAt))
        {
            var blockDuration = TimeSpan.FromSeconds(30);
            var blockedUntil = receivedAt.Add(blockDuration);
            var blockedState = _sensorStateStore.Block(reading.SensorId, receivedAt, blockDuration);

            if (blockedState is null)
            {
                blockedState = new SensorStateDto
                {
                    SensorId = reading.SensorId,
                    LastMessageTime = existingState?.LastMessageTime ?? receivedAt,
                    IsActive = existingState?.IsActive ?? true,
                    Quality = existingState?.Quality ?? reading.Quality,
                    BlockedUntil = blockedUntil,
                    LastMessageId = existingState?.LastMessageId ?? 0
                };
            }


            await _readingPersistence.SaveSensorStateAsync(
                blockedState,
                cancellationToken);

            _logger.LogWarning(
                "Sensor {SensorId} exceeded rate limit and is blocked until {BlockedUntil}.",
                reading.SensorId,
                blockedState.BlockedUntil);

            return StatusCode(StatusCodes.Status429TooManyRequests, new IngestReadingResponseDto
            {
                SensorId = reading.SensorId,
                MessageId = reading.MessageId,
                Accepted = false,
                Message = $"Rate limit exceeded. Sensor is blocked until {blockedState.BlockedUntil:O}."
            });
        }

        var replayValidationError = ValidateReplayProtection(
            reading,
            existingState,
            receivedAt);

        if (replayValidationError is not null)
        {
            _logger.LogWarning(
                "Reading rejected by replay protection. SensorId={SensorId}, MessageId={MessageId}, Reason={Reason}",
                reading.SensorId,
                reading.MessageId,
                replayValidationError);

            return BadRequest(new IngestReadingResponseDto
            {
                SensorId = reading.SensorId,
                MessageId = reading.MessageId,
                Accepted = false,
                Message = replayValidationError
            });
        }

        var sensorState = _sensorStateStore.UpdateFromReading(reading, receivedAt);

        _logger.LogInformation(
            "Reading accepted. SensorId={SensorId}, MessageId={MessageId}, Temperature={Temperature}, Quality={Quality}, AlarmPriority={AlarmPriority}, Timestamp={Timestamp}",
            reading.SensorId,
            reading.MessageId,
            reading.Temperature,
            reading.Quality,
            reading.AlarmPriority,
            reading.Timestamp);

        _logger.LogInformation(
            "Sensor state updated. SensorId={SensorId}, LastMessageTime={LastMessageTime}, IsActive={IsActive}, LastMessageId={LastMessageId}",
            sensorState.SensorId,
            sensorState.LastMessageTime,
            sensorState.IsActive,
            sensorState.LastMessageId);

        _alarmConsoleWriter.WriteAlarm(reading);
        AlarmEventEntity? alarmEvent = null;
        if (reading.AlarmPriority > AlarmPriority.None)
        {
            var alarm = new AlarmNotificationDto
            {
                SensorId = reading.SensorId,
                Temperature = reading.Temperature,
                AlarmPriority = reading.AlarmPriority,
                Timestamp = reading.Timestamp,
                ReceivedAt = receivedAt,
                MessageId = reading.MessageId
            };

            var notificationResult = await _alarmNotificationClient.SendAlarmAsync(
                alarm,
                cancellationToken);

            alarmEvent = new AlarmEventEntity
            {
                SensorId = reading.SensorId,
                Temperature = reading.Temperature,
                SensorTimestamp = reading.Timestamp.ToUniversalTime(),
                ReceivedAt = receivedAt.ToUniversalTime(),
                AlarmPriority = reading.AlarmPriority,
                MessageId = reading.MessageId,
                NotificationAttempted = notificationResult.Attempted,
                NotificationSucceeded = notificationResult.Succeeded,
                NotificationError = TruncateNotificationError(notificationResult.Error),
                CreatedAt = DateTimeOffset.UtcNow
            };
        }
        await _readingPersistence.SaveAcceptedReadingAsync(
            reading,
            sensorState,
            receivedAt,
            alarmEvent,
            cancellationToken);

        return Ok(new IngestReadingResponseDto
        {
            SensorId = reading.SensorId,
            MessageId = reading.MessageId,
            Accepted = true,
            Message = "Reading accepted."
        });
    }


    private async Task<SensorReadingDto?> DecryptAndValidateSecureRequestAsync(
    SecureSensorReadingRequestDto request,
    CancellationToken cancellationToken)
    {
        try
        {
            var aesKeyPath = _configuration["Security:AesKeyPath"];

            if (string.IsNullOrWhiteSpace(aesKeyPath))
            {
                _logger.LogError("Security:AesKeyPath is not configured.");
                return null;
            }
            var resolvedAesKeyPath = ResolveConfiguredPath(aesKeyPath);

            var aesKeyBase64 = await System.IO.File.ReadAllTextAsync(
                resolvedAesKeyPath,
                cancellationToken);

            var aesKey = Convert.FromBase64String(
                aesKeyBase64.Trim());

            var publicKeyPath = _configuration["Security:SensorPublicKeyPath"];

            if (string.IsNullOrWhiteSpace(publicKeyPath))
            {
                _logger.LogError("Security:SensorPublicKeyPath is not configured.");
                return null;
            }

            var resolvedPublicKeyPath = ResolveConfiguredPath(publicKeyPath);

            var publicKeyPem = await System.IO.File.ReadAllTextAsync(
                resolvedPublicKeyPath,
                cancellationToken);

            var dataToVerify =
                $"{request.SensorId}.{request.Iv}.{request.EncryptedPayload}";

            var signatureValid = RsaPayloadSigner.Verify(
                dataToVerify,
                request.Signature,
                publicKeyPem);

            if (!signatureValid)
            {
                _logger.LogWarning(
                    "Invalid signature for SensorId={SensorId}.",
                    request.SensorId);

                return null;
            }

            var json = AesPayloadProtector.Decrypt(
                request.EncryptedPayload,
                request.Iv,
                aesKey);

            var reading = JsonSerializer.Deserialize<SensorReadingDto>(
                json,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

            if (reading is null)
            {
                return null;
            }

            if (!string.Equals(
                    reading.SensorId,
                    request.SensorId,
                    StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning(
                    "SensorId mismatch. Request SensorId={RequestSensorId}, Payload SensorId={PayloadSensorId}.",
                    request.SensorId,
                    reading.SensorId);

                return null;
            }

            return reading;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to decrypt or verify secure sensor reading.");

            return null;
        }
    }

    private static string ResolveConfiguredPath(string configuredPath)
    {
        if (Path.IsPathRooted(configuredPath))
        {
            return configuredPath;
        }

        var currentDirectoryPath = Path.Combine(
            Directory.GetCurrentDirectory(),
            configuredPath);

        if (System.IO.File.Exists(currentDirectoryPath))
        {
            return currentDirectoryPath;
        }

        var baseDirectoryPath = Path.Combine(
            AppContext.BaseDirectory,
            configuredPath);

        if (System.IO.File.Exists(baseDirectoryPath))
        {
            return baseDirectoryPath;
        }

        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());

        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, configuredPath);

            if (System.IO.File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return configuredPath;
    }

    private async Task<SensorStateDto?> GetStateForReplayCheckAsync(
    string sensorId,
    DateTimeOffset receivedAt,
    CancellationToken cancellationToken)
    {
        var databaseState = await _dbContext.SensorStates
            .AsNoTracking()
            .FirstOrDefaultAsync(
                state => state.SensorId == sensorId,
                cancellationToken);

        if (databaseState is not null)
        {
            return new SensorStateDto
            {
                SensorId = databaseState.SensorId,
                LastMessageTime = databaseState.LastMessageTime,
                IsActive = receivedAt - databaseState.LastMessageTime <= TimeSpan.FromSeconds(10),
                Quality = databaseState.Quality,
                BlockedUntil = databaseState.BlockedUntil,
                LastMessageId = databaseState.LastMessageId
            };
        }

        var memoryState = _sensorStateStore.Get(sensorId, receivedAt);

        return memoryState;
    }

    private static string? ValidateReplayProtection(
        SensorReadingDto reading,
        SensorStateDto? existingState,
        DateTimeOffset receivedAt)
    {
        var timestampUtc = reading.Timestamp.ToUniversalTime();

        if (receivedAt - timestampUtc > MaxMessageAge)
        {
            return $"Message timestamp is too old. Timestamp={reading.Timestamp:O}, ReceivedAt={receivedAt:O}.";
        }

        if (timestampUtc - receivedAt > MaxFutureSkew)
        {
            return $"Message timestamp is too far in the future. Timestamp={reading.Timestamp:O}, ReceivedAt={receivedAt:O}.";
        }

        if (existingState is not null &&
            reading.MessageId <= existingState.LastMessageId)
        {
            return $"Replay detected. MessageId={reading.MessageId}, LastMessageId={existingState.LastMessageId}.";
        }

        return null;
    }

    private static string? Validate(SensorReadingDto? reading)
    {
        if (reading is null)
        {
            return "Request body is required.";
        }

        if (string.IsNullOrWhiteSpace(reading.SensorId))
        {
            return "SensorId is required.";
        }

        if (reading.MessageId <= 0)
        {
            return "MessageId must be positive.";
        }

        if (reading.Timestamp == default)
        {
            return "Timestamp is required.";
        }

        if (double.IsNaN(reading.Temperature) || double.IsInfinity(reading.Temperature))
        {
            return "Temperature must be a finite number.";
        }

        return null;
    }

    private static string? TruncateNotificationError(string? error)
    {
        const int maxLength = 1000;

        if (string.IsNullOrWhiteSpace(error))
        {
            return null;
        }

        return error.Length <= maxLength
            ? error
            : error[..maxLength];
    }
}
