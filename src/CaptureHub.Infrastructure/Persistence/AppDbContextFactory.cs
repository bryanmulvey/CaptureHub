using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CaptureHub.Infrastructure.Persistence;

/// <summary>Design-time factory for `dotnet ef`. Never connects; the connection string is only a placeholder.</summary>
public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("CAPTUREHUB_DESIGN_CONNECTION")
            ?? "Host=localhost;Database=capturehub_design;Username=design;Password=design";
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DatabaseConfiguration.Configure(options, connection);
        return new AppDbContext(options.Options);
    }
}
