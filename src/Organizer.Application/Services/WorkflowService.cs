using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;

namespace Organizer.Application.Services;

public class WorkflowService(
    IIndexBuilder indexBuilder,
    IFileCreatedDateUpdater fileCreatedDateUpdater,
    ILogger<WorkflowService> logger,
    IHostApplicationLifetime hostApplicationLifetime,
    IOptions<OrganizerOptions> config) : BackgroundService
{
    private readonly IIndexBuilder indexBuilder = indexBuilder;
    private readonly IFileCreatedDateUpdater fileCreatedDateUpdater = fileCreatedDateUpdater;
    private readonly ILogger<WorkflowService> logger = logger;
    private readonly IHostApplicationLifetime hostApplicationLifetime = hostApplicationLifetime;
    private readonly IOptions<OrganizerOptions> config = config;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("WorkflowService.RunAsync");

        var stopwatch = Stopwatch.StartNew();
        var total = IndexRunResult.Empty;

        foreach (var sourceDirectory in config.Value.DirectoriesToProcess)
        {
            total += await indexBuilder.BuildIndexAsync(sourceDirectory, stoppingToken);
        }

        var elapsed = stopwatch.Elapsed.TotalSeconds;
        logger.LogInformation(
            "Indexing: {New} new, {Updated} updated, {Unchanged} unchanged (skipped), {Pruned} pruned, {Failed} failed; {Processed} files in {ElapsedSeconds:F3} s ({FilesPerSecond:F2} files/sec)",
            total.New, total.Updated, total.Unchanged, total.Pruned, total.Failed, total.Processed, elapsed,
            elapsed > 0 ? total.Processed / elapsed : 0);

        await fileCreatedDateUpdater.UpdateFileCreatedDatesAsync(stoppingToken);

        logger.LogInformation("WorkflowService.RunAsync: {ElapsedMilliseconds} ms", stopwatch.ElapsedMilliseconds);
        hostApplicationLifetime.StopApplication();
    }
}
