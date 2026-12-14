using Microsoft.EntityFrameworkCore;

namespace CaptureHub.Infrastructure.Persistence;

public static class DatabaseConfiguration
{
    public static void Configure(DbContextOptionsBuilder options, string connectionString)
    {
        options
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsHistoryTable(AppDbContext.MigrationsHistoryTable)
                .UseNodaTime())
            .UseSnakeCaseNamingConvention();
    }
}
