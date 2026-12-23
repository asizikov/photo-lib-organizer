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
        var processed = 0L;
        var indexed = 0L;

        foreach (var sourceDirectory in config.Value.DirectoriesToProcess)
        {
            var result = await indexBuilder.BuildIndexAsync(sourceDirectory, stoppingToken);
            processed += result.Processed;
            indexed += result.Indexed;
        }

        var elapsed = stopwatch.Elapsed.TotalSeconds;
        logger.LogInformation("Indexing: indexed {Indexed} of {Processed} files in {ElapsedSeconds:F3} s ({FilesPerSecond:F2} files/sec)",
            indexed, processed, elapsed, elapsed > 0 ? processed / elapsed : 0);

        await fileCreatedDateUpdater.UpdateFileCreatedDatesAsync(stoppingToken);

        logger.LogInformation("WorkflowService.RunAsync: {ElapsedMilliseconds} ms", stopwatch.ElapsedMilliseconds);
        hostApplicationLifetime.StopApplication();
    }
}