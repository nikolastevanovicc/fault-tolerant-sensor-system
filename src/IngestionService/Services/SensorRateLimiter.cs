using System.Collections.Concurrent;

namespace IngestionService.Services
{
    public sealed class SensorRateLimiter : ISensorRateLimiter
    {
        private static readonly TimeSpan Window = TimeSpan.FromSeconds(1);
        private const int MaxMessagesPerWindow = 10;

        private readonly ConcurrentDictionary<string, SensorWindow> _windows = new(
            StringComparer.OrdinalIgnoreCase);

        public bool IsLimitExceeded(string sensorId, DateTimeOffset receivedAt)
        {
            var window = _windows.GetOrAdd(sensorId, _ => new SensorWindow());

            lock (window.Lock)
            {
                while (window.MessageTimes.Count > 0 &&
                       receivedAt - window.MessageTimes.Peek() > Window)
                {
                    window.MessageTimes.Dequeue();
                }

                window.MessageTimes.Enqueue(receivedAt);

                return window.MessageTimes.Count > MaxMessagesPerWindow;
            }
        }

        private sealed class SensorWindow
        {
            public object Lock { get; } = new();

            public Queue<DateTimeOffset> MessageTimes { get; } = new();
        }
    }
}
