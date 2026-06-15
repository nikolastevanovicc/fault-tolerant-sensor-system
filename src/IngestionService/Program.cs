using IngestionService.Services;
using Microsoft.EntityFrameworkCore;
using Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddHttpClient<IAlarmNotificationClient, HttpAlarmNotificationClient>(client =>
{
    var baseUrl = builder.Configuration["NotificationService:BaseUrl"];

    if (string.IsNullOrWhiteSpace(baseUrl))
    {
        throw new InvalidOperationException("NotificationService:BaseUrl is not configured.");
    }

    client.BaseAddress = new Uri(baseUrl);
});
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));
builder.Services.AddHostedService<DatabaseInitializer>();
builder.Services.AddScoped<IReadingPersistence, PostgresReadingPersistence>();
builder.Services.AddSingleton<ISensorStateStore, SensorStateStore>();
builder.Services.AddSingleton<AlarmConsoleWriter>();
builder.Services.AddSingleton<ISensorRateLimiter, SensorRateLimiter>();
var app = builder.Build();

app.UseHttpsRedirection();

app.MapControllers();

app.MapGet("/health", () => Results.Ok(new { Status = "Healthy" }));

app.Run();
