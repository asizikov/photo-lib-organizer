using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;

namespace Organizer.Application.Services;

public class WorkflowService : BackgroundService
{
    private readonly IIndexBuilder indexBuilder;
    private readonly IFileCreatedDateUpdater fileCreatedDateUpdater;
    private readonly ILogger<WorkflowService> logger;
    private readonly IHostApplicationLifetime hostApplicationLifetime;
    private readonly IOptions<OrganizerOptions> config;

    public WorkflowService(IIndexBuilder indexBuilder, IFileCreatedDateUpdater fileCreatedDateUpdater,
        ILogger<WorkflowService> logger,
        IHostApplicationLifetime hostApplicationLifetime, IOptions<OrganizerOptions> config)
    {
        this.indexBuilder = indexBuilder;
        this.fileCreatedDateUpdater = fileCreatedDateUpdater;
        this.logger = logger;
        this.hostApplicationLifetime = hostApplicationLifetime;
        this.config = config;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("WorkflowService.RunAsync");

        var stopwatch = Stopwatch.StartNew();
        
        foreach (var sourceDirectory in config.Value.DirectoriesToProcess)
        {
            await indexBuilder.BuildIndexAsync(sourceDirectory, stoppingToken);
        }

        await fileCreatedDateUpdater.UpdateFileCreatedDatesAsync(stoppingToken);

        logger.LogInformation("WorkflowService.RunAsync: {ElapsedMilliseconds} ms", stopwatch.ElapsedMilliseconds);
        hostApplicationLifetime.StopApplication();
    }
}