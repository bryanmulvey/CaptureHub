using CaptureHub.Application.Health;
using CaptureHub.Infrastructure.Persistence;
using CaptureHub.Infrastructure.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CaptureHub.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString, DataRoot dataRoot)
    {
        services.AddDbContext<AppDbContext>(options => DatabaseConfiguration.Configure(options, connectionString));
        services.AddSingleton(dataRoot);

        // The key ring lives on the private volume, separate from the database (spec 04/08).
        services.AddDataProtection()
            .SetApplicationName("CaptureHub")
            .PersistKeysToFileSystem(new DirectoryInfo(dataRoot.Keys));

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReadinessCheck, DatabaseReadinessCheck>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReadinessCheck, StorageReadinessCheck>());
        return services;
    }
}
