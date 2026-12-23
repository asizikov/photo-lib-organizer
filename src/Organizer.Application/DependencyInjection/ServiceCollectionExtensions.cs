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
        IConfiguration contextConfiguration)
    {
        var connectionString = contextConfiguration.GetConnectionString("PhotolibOrganizerDb");
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(connectionString));

        services.AddTransient<IFileDataExtractorService, FileDataExtractorService>();
        services.AddSingleton<IFileNameParser, FileNameParser>();
        services.AddSingleton<IIndexBuilder, IndexBuilder>();
        services.AddSingleton<IFileCreatedDateUpdater, FileCreatedDateUpdater>();
        services.AddScoped<IPhotoFileIndexer, PhotoFileIndexer>();
        services.AddScoped<IPhotoFileStore, PhotoFileStore>();
        services.AddHostedService<WorkflowService>();
        services.AddOptions<OrganizerOptions>()
            .Bind(contextConfiguration.GetSection(OrganizerOptions.Key))
            .Validate(options => options.MaxDegreeOfParallelism > 0, "MaxDegreeOfParallelism must be greater than zero.")
            .Validate(options => options.DirectoriesToProcess.All(path => !string.IsNullOrWhiteSpace(path)),
                "DirectoriesToProcess must not contain blank paths. Configure a photo directory before running.")
            .ValidateOnStart();
        return services;
    }
}