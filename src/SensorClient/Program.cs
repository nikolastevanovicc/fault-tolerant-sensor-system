using Microsoft.Extensions.Configuration;
using SensorClient;
using SensorClient.Simulation;
using Shared.Dtos;
using Shared.Enums;
using Shared.Security;
using System.Net.Http.Json;
using System.Text.Json;

var sensors = new[]
{
    new SimulatedSensor("sensor-001", 35, 72, DataQuality.Good, new AlarmThresholds(50, 60, 68)),
    new SimulatedSensor("sensor-002", 36, 74, DataQuality.Good, new AlarmThresholds(52, 62, 70)),
    new SimulatedSensor("sensor-003", 34, 70, DataQuality.Good, new AlarmThresholds(49, 59, 66)),
    new SimulatedSensor("sensor-004", 37, 76, DataQuality.Good, new AlarmThresholds(53, 64, 72)),
    new SimulatedSensor("sensor-005", 33, 69, DataQuality.Good, new AlarmThresholds(48, 58, 65))
};

SensorClientOptions options;
try
{
    options = SensorClientOptions.Parse(args, sensors[^1].SensorId);
}
catch (Exception ex) when (ex is ArgumentException or UriFormatException)
{
    Console.Error.WriteLine($"Invalid SensorClient arguments: {ex.Message}");
    Console.Error.WriteLine(
        "Usage: SensorClient [baseAddress] [--malicious-demo] [--malicious-sensor <sensorId>] [--malicious-offset <double>]");
    return;
}

if (options.MaliciousDemoEnabled
    && !sensors.Any(sensor => string.Equals(sensor.SensorId, options.MaliciousSensorId, StringComparison.OrdinalIgnoreCase)))
{
    Console.Error.WriteLine($"Malicious sensor '{options.MaliciousSensorId}' is not configured.");
    return;
}

if (options.DosDemoEnabled
    && !sensors.Any(sensor => string.Equals(sensor.SensorId, options.DosSensorId, StringComparison.OrdinalIgnoreCase)))
{
    Console.Error.WriteLine($"DoS sensor '{options.DosSensorId}' is not configured.");
    return;
}

using var client = new HttpClient
{
    BaseAddress = options.BaseAddress
};


using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

var configuration = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("src/SensorClient/appsettings.Development.json", optional: false)
    .Build();

var aesKeyPath = configuration["Security:AesKeyPath"]
    ?? throw new InvalidOperationException("Security:AesKeyPath is not configured.");

var privateKeyPath = configuration["Security:SensorPrivateKeyPath"]
    ?? throw new InvalidOperationException("Security:SensorPrivateKeyPath is not configured.");

var resolvedAesKeyPath = ResolveConfiguredPath(aesKeyPath);

var aesKeyBase64 = await File.ReadAllTextAsync(
    resolvedAesKeyPath,
    cancellation.Token);

var aesKey = Convert.FromBase64String(aesKeyBase64.Trim());

var resolvedPrivateKeyPath = ResolveConfiguredPath(privateKeyPath);

var privateKeyPem = await File.ReadAllTextAsync(
    resolvedPrivateKeyPath,
    cancellation.Token);

var generator = new SensorReadingGenerator();
var consoleWriter = new ConsoleReadingWriter();
var lastMessageIds = await LoadLastMessageIdsAsync(client, cancellation.Token);
var tasks = sensors.Select(sensor => RunSensorAsync(sensor, client, generator, consoleWriter, options, lastMessageIds, aesKey,
    privateKeyPem, cancellation.Token));

Console.WriteLine($"Sending readings to {client.BaseAddress}api/readings");
if (options.MaliciousDemoEnabled)
{
    Console.WriteLine("Malicious demo mode is active.");
    Console.WriteLine($"Malicious SensorId: {options.MaliciousSensorId}");
    Console.WriteLine($"Malicious offset: {options.MaliciousOffset:0.0###} C");
}

if (options.DosDemoEnabled)
{
    Console.WriteLine("DoS demo mode is active.");
    Console.WriteLine($"DoS SensorId: {options.DosSensorId}");
    Console.WriteLine($"DoS burst count: {options.DosBurstCount}");
}

Console.WriteLine("Press Ctrl+C to stop.");

await Task.WhenAll(tasks);
Console.WriteLine("Sensor simulation stopped.");

static async Task RunSensorAsync(
    SimulatedSensor sensor,
    HttpClient client,
    SensorReadingGenerator generator,
    ConsoleReadingWriter consoleWriter,
    SensorClientOptions options,
    Dictionary<string, long> lastMessageIds,
    byte[] aesKey,
    string privateKeyPem,
    CancellationToken cancellationToken)
{
    var messageId = lastMessageIds.TryGetValue(sensor.SensorId, out var lastMessageId)
    ? lastMessageId
    : 0L;

    while (!cancellationToken.IsCancellationRequested)
    {
        if (options.DosDemoEnabled
            && string.Equals(sensor.SensorId, options.DosSensorId, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"[DOS] {sensor.SensorId}: sending {options.DosBurstCount} messages as fast as possible.");

            for (var i = 0; i < options.DosBurstCount; i++)
            {
                messageId++;

                var dosReading = generator.CreateReading(sensor, messageId);

                await SendReadingAsync(
                    client,
                    dosReading,
                    consoleWriter,
                    aesKey,
                    privateKeyPem,
                    cancellationToken);
            }

            var dosDelay = TimeSpan.FromSeconds(5);

            try
            {
                await Task.Delay(dosDelay, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            continue;
        }
        messageId++;
        var reading = generator.CreateReading(sensor, messageId);

        if (options.MaliciousDemoEnabled
            && string.Equals(sensor.SensorId, options.MaliciousSensorId, StringComparison.OrdinalIgnoreCase))
        {
            var originalTemperature = reading.Temperature;
            var maliciousTemperature = Math.Round(originalTemperature + options.MaliciousOffset, 2);
            reading = reading with
            {
                Temperature = maliciousTemperature,
                AlarmPriority = sensor.AlarmThresholds.GetPriority(maliciousTemperature)
            };

            Console.WriteLine(
                $"[MALICIOUS] {sensor.SensorId}: original {originalTemperature} C, malicious {maliciousTemperature} C");
        }

        await SendReadingAsync(client, reading, consoleWriter, aesKey,
                    privateKeyPem, cancellationToken);

        var delaySeconds = Random.Shared.Next(1, 11);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            break;
        }
    }
}

static string ResolveConfiguredPath(string configuredPath)
{
    if (Path.IsPathRooted(configuredPath))
    {
        return configuredPath;
    }

    var currentDirectoryPath = Path.Combine(
        Directory.GetCurrentDirectory(),
        configuredPath);

    if (File.Exists(currentDirectoryPath))
    {
        return currentDirectoryPath;
    }

    var baseDirectoryPath = Path.Combine(
        AppContext.BaseDirectory,
        configuredPath);

    if (File.Exists(baseDirectoryPath))
    {
        return baseDirectoryPath;
    }

    var directory = new DirectoryInfo(Directory.GetCurrentDirectory());

    while (directory is not null)
    {
        var candidate = Path.Combine(directory.FullName, configuredPath);

        if (File.Exists(candidate))
        {
            return candidate;
        }

        directory = directory.Parent;
    }

    return configuredPath;
}

static async Task<Dictionary<string, long>> LoadLastMessageIdsAsync(
    HttpClient client,
    CancellationToken cancellationToken)
{
    try
    {
        var sensorStates = await client.GetFromJsonAsync<List<SensorStateDto>>(
            "api/sensors",
            cancellationToken);

        return sensorStates?
            .ToDictionary(
                state => state.SensorId,
                state => state.LastMessageId,
                StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    }
    catch (Exception ex)
    {
        Console.WriteLine(
            $"Could not load sensor states from server. Starting message IDs from 0. Reason: {ex.Message}");

        return new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    }
}

static async Task SendReadingAsync(
    HttpClient client,
    SensorReadingDto reading,
    ConsoleReadingWriter consoleWriter,
    byte[] aesKey,
    string privateKeyPem,
    CancellationToken cancellationToken)
{
    try
    {
        var json = JsonSerializer.Serialize(reading);

        var encrypted = AesPayloadProtector.Encrypt(json, aesKey);

        var dataToSign = $"{reading.SensorId}.{encrypted.Iv}.{encrypted.EncryptedPayload}";

        var signature = RsaPayloadSigner.Sign(dataToSign, privateKeyPem);

        var secureRequest = new SecureSensorReadingRequestDto
        {
            SensorId = reading.SensorId,
            EncryptedPayload = encrypted.EncryptedPayload,
            Iv = encrypted.Iv,
            Signature = signature
        };

        using var response = await client.PostAsJsonAsync("api/readings", secureRequest, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<IngestReadingResponseDto>(cancellationToken);

        consoleWriter.WriteSentReading(reading, (int)response.StatusCode);

        if (result is { Accepted: false })
        {
            consoleWriter.WriteRejectedReading(reading, result.Message);
        }
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
    }
    catch (HttpRequestException ex)
    {
        consoleWriter.WriteRequestFailure(reading, ex.Message);
    }
}


