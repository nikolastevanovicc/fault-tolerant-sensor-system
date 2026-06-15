using Microsoft.AspNetCore.SignalR.Client;
using Shared.Dtos;
using Shared.Enums;

namespace MonitoringClient
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            var hubUrl = args.Length > 0
                ? args[0]
                : "http://localhost:5100/alarmHub";

            Console.WriteLine("SNUS Monitoring Client");
            Console.WriteLine($"Connecting to SignalR hub: {hubUrl}");
            Console.WriteLine("Press Ctrl+C to stop.");
            Console.WriteLine();

            await using var connection = new HubConnectionBuilder()
                .WithUrl(hubUrl)
                .WithAutomaticReconnect()
                .Build();

            connection.On<AlarmNotificationDto>("AlarmReceived", alarm =>
            {
                var previousColor = Console.ForegroundColor;
                Console.ForegroundColor = GetColor(alarm.AlarmPriority);

                Console.WriteLine(
                    $"[{DateTimeOffset.Now:HH:mm:ss}] ALARM received | " +
                    $"Sensor={alarm.SensorId}, " +
                    $"MessageId={alarm.MessageId}, " +
                    $"Temperature={alarm.Temperature} C, " +
                    $"Priority={(int)alarm.AlarmPriority}, " +
                    $"MeasuredAt={alarm.Timestamp:HH:mm:ss}, " +
                    $"ReceivedAt={alarm.ReceivedAt:HH:mm:ss}");

                Console.ForegroundColor = previousColor;
            });

            connection.Reconnecting += error =>
            {
                Console.WriteLine($"Connection lost. Reconnecting... {error?.Message}");
                return Task.CompletedTask;
            };

            connection.Reconnected += connectionId =>
            {
                Console.WriteLine($"Reconnected. ConnectionId={connectionId}");
                return Task.CompletedTask;
            };

            connection.Closed += error =>
            {
                Console.WriteLine($"Connection closed. {error?.Message}");
                return Task.CompletedTask;
            };

            await connection.StartAsync();

            Console.WriteLine("Connected to NotificationService.");
            Console.WriteLine("Waiting for alarms...");
            Console.WriteLine();

            await Task.Delay(Timeout.Infinite);
        }

        private static ConsoleColor GetColor(AlarmPriority priority)
        {
            return priority switch
            {
                AlarmPriority.Low => ConsoleColor.Yellow,
                AlarmPriority.Medium => ConsoleColor.DarkYellow,
                AlarmPriority.High => ConsoleColor.Red,
                _ => ConsoleColor.Gray
            };
        }
    }
}