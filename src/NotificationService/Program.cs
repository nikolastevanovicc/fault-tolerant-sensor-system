using NotificationService.Hubs;

namespace NotificationService
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            builder.Services.AddControllers();
            builder.Services.AddOpenApi();

            // Dodajemo SignalR servis, da aplikacija može da koristi Hub-ove.
            builder.Services.AddSignalR();

            // CORS podešavanje je korisno ako se kasnije browser/web klijent
            // povezuje na SignalR hub sa druge adrese/porta.
            builder.Services.AddCors(options =>
            {
                options.AddDefaultPolicy(policy =>
                {
                    policy
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        .SetIsOriginAllowed(_ => true)
                        .AllowCredentials();
                });
            });

            var app = builder.Build();

            if (app.Environment.IsDevelopment())
            {
                app.MapOpenApi();
            }

            app.UseHttpsRedirection();

            app.UseCors();

            app.UseAuthorization();

            app.MapControllers();

            // SignalR endpoint na koji će se MonitoringClient povezivati.
            app.MapHub<AlarmHub>("/alarmHub");

            // Običan test endpoint da proverimo da li NotificationService radi.
            app.MapGet("/health", () => Results.Ok(new { Status = "Healthy" }));

            app.Run();
        }
    }
}
