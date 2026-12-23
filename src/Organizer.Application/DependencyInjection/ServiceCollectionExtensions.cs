using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Organizer.Application.Configuration;
using Organizer.Application.Persistence;
using Organizer.Application.Services;

namespace Organizer.Application.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddApplication(this IServiceCollection services,
        IConfiguration contextConfiguration, string? connectionString = null, string[]? directories = null)
    {
        connectionString ??= SqliteDatabase.GetConnectionString(contextConfiguration);
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connectionString));

        services.AddTransient<IFileDataExtractorService, FileDataExtractorService>();
        services.AddSingleton<IFileNameParser, FileNameParser>();
        services.AddSingleton<IIndexBuilder, IndexBuilder>();
        services.AddSingleton<IFileCreatedDateUpdater, FileCreatedDateUpdater>();
        services.AddScoped<IPhotoFileIndexer, PhotoFileIndexer>();
        services.AddScoped<IPhotoFileStore, PhotoFileStore>();
        services.AddSingleton<SqliteDatabase>();
        services.AddScoped<DuplicateFinder>();
        services.AddOptions<OrganizerOptions>()
            .Bind(contextConfiguration.GetSection(OrganizerOptions.Key))
            .PostConfigure(options =>
            {
                if (directories is { Length: > 0 })
                    options.DirectoriesToProcess = directories;
            })
            .Validate(options => options.MaxDegreeOfParallelism > 0, "MaxDegreeOfParallelism must be greater than zero.")
            .Validate(options => options.WriteBatchSize > 0, "WriteBatchSize must be greater than zero.")
            .Validate(options => options.DirectoriesToProcess.All(path => !string.IsNullOrWhiteSpace(path)),
                "DirectoriesToProcess must not contain blank paths. Configure a photo directory before running.")
            .ValidateOnStart();
        return services;
    }
}