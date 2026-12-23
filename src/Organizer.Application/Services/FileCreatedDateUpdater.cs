using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Organizer.Infrastructure.Persistence;

namespace Organizer.Application.Services;

public interface IFileCreatedDateUpdater
{
    Task UpdateFileCreatedDatesAsync(CancellationToken cancellationToken);
}

public class FileCreatedDateUpdater : IFileCreatedDateUpdater
{
    private readonly IServiceScopeFactory scopeFactory;
    private readonly ILogger<FileCreatedDateUpdater> logger;

    public FileCreatedDateUpdater(IServiceScopeFactory scopeFactory,
        ILogger<FileCreatedDateUpdater> logger)
    {
        this.scopeFactory = scopeFactory;
        this.logger = logger;
    }
    
    public async Task UpdateFileCreatedDatesAsync(CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<FileData>(new BoundedChannelOptions(1000)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = false
        });
        var writer = channel.Writer;
        var consumerTasks = InitConsumerTasks(channel, cancellationToken);

        var producerTask = Task.Run(() => ProducerTask(writer, cancellationToken), cancellationToken);

        await Task.WhenAll(producerTask, Task.WhenAll(consumerTasks));
    }
    
    private async Task ProducerTask(ChannelWriter<FileData> writer, CancellationToken stoppingToken)
    {
        logger.LogInformation("ProducerTasks started");

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();

            await foreach (var file in context.PhotoFiles
                               .AsNoTracking()
                               .Where(x => x.PhotoTaken != x.FileCreated && x.PhotoTaken != null)
                               .AsAsyncEnumerable().WithCancellation(stoppingToken))
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    logger.LogInformation("CancellationRequested");
                    break;
                }

                await writer.WriteAsync(new FileData(file.Id, file.FilePath, file.PhotoTaken!.Value), stoppingToken);
            }
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private IEnumerable<Task> InitConsumerTasks(Channel<FileData> channel, CancellationToken stoppingToken)
    {
        var tasks = new List<Task>();
        for (var i = 0; i < 10; i++)
        {
            tasks.Add(Task.Run(ConsumerTask, CancellationToken.None));
        }

        return tasks;

        async Task ConsumerTask()
        {
            var taskId = Guid.NewGuid();
            logger.LogInformation("Consumer Thread {TaskId} started", taskId);
            var counter = 0L;
            while (await channel.Reader.WaitToReadAsync(stoppingToken))
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    logger.LogInformation("CancellationRequested stopping thread {TaskId}", taskId);
                    break;
                }

                if (channel.Reader.TryRead(out var fileData) && await UpdateFileAsync(fileData, stoppingToken))
                {
                    counter++;
                }
            }
            logger.LogInformation("Update File Created Dates Thread {TaskId} finished. Updated {Counter} files", taskId, counter);
        }
    }

    private async Task<bool> UpdateFileAsync(FileData fileData, CancellationToken stoppingToken)
    {
        try
        {
            File.SetCreationTime(fileData.FilePath, fileData.PhotoTaken);

            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var photoFile = await context.PhotoFiles.FirstOrDefaultAsync(x => x.Id == fileData.Id, stoppingToken);
            if (photoFile is null)
            {
                logger.LogWarning("File {FilePath} no longer exists in the database, skipping", fileData.FilePath);
                return false;
            }

            photoFile.FileCreated = fileData.PhotoTaken;
            await context.SaveChangesAsync(stoppingToken);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to update created date for file {FilePath}, skipping", fileData.FilePath);
            return false;
        }
    }

    private record FileData(Guid Id, string FilePath, DateTime PhotoTaken);
}