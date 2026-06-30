using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Persistence;

public sealed class DatabaseInitializer : IHostedService
{
    private const int MaxMigrationAttempts = 10;
    private static readonly TimeSpan MigrationRetryDelay = TimeSpan.FromSeconds(3);

    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(
        IServiceProvider serviceProvider,
        ILogger<DatabaseInitializer> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        for (var attempt = 1; attempt <= MaxMigrationAttempts; attempt++)
        {
            try
            {
                _logger.LogInformation(
                    "Applying PostgreSQL database migrations. Attempt={Attempt}/{MaxAttempts}",
                    attempt,
                    MaxMigrationAttempts);

                await dbContext.Database.MigrateAsync(cancellationToken);

                _logger.LogInformation("PostgreSQL database migrations applied.");
                return;
            }
            catch (Exception ex) when (attempt < MaxMigrationAttempts && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex,
                    "PostgreSQL database migration attempt failed. Retrying in {RetryDelaySeconds} seconds.",
                    MigrationRetryDelay.TotalSeconds);

                await Task.Delay(MigrationRetryDelay, cancellationToken);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
