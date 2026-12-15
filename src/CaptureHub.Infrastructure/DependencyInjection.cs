using CaptureHub.Application.Capture;
using CaptureHub.Application.Health;
using CaptureHub.Application.Notes;
using CaptureHub.Application.Tags;
using CaptureHub.Infrastructure.Capture;
using CaptureHub.Infrastructure.Jobs;
using CaptureHub.Infrastructure.Notes;
using CaptureHub.Infrastructure.Identity;
using CaptureHub.Infrastructure.Persistence;
using CaptureHub.Infrastructure.Storage;
using CaptureHub.Infrastructure.Tags;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;

namespace CaptureHub.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        string connectionString,
        DataRoot dataRoot,
        int trashRetentionDays = CaptureHub.Domain.Notes.NoteLifecycle.DefaultTrashRetentionDays)
    {
        services.AddDbContext<AppDbContext>(options => DatabaseConfiguration.Configure(options, connectionString));
        services.AddSingleton(dataRoot);
        services.TryAddSingleton<IClock>(SystemClock.Instance);
        services.AddOwnerIdentity();
        services.AddScoped<INoteService, NoteService>();
        services.AddScoped<ITagService, TagService>();
        services.AddScoped<ICaptureService, CaptureService>();
        services.AddScoped<ITrashRetention, TrashRetention>();
        services.AddSingleton<NoteCursorCodec>();
        services.AddSingleton<TagCursorCodec>();
        services.AddSingleton(new TrashRetentionOptions(trashRetentionDays));

        services.AddOptions<BackgroundJobsOptions>();
        services.AddSingleton(new JobStorageSettings(connectionString));
        services.AddScoped<MaintenanceJobs>();
        services.AddSingleton<BackgroundJobsHost>();
        services.AddHostedService(sp => sp.GetRequiredService<BackgroundJobsHost>());

        // The key ring lives on the private volume, separate from the database (spec 04/08).
        services.AddDataProtection()
            .SetApplicationName("CaptureHub")
            .PersistKeysToFileSystem(new DirectoryInfo(dataRoot.Keys));

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReadinessCheck, DatabaseReadinessCheck>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReadinessCheck, StorageReadinessCheck>());
        return services;
    }
}
