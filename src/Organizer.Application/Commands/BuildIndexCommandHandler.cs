using System.Threading.Channels;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Organizer.Application.Commands;

public class BuildIndexCommandHandler : IRequestHandler<BuildIndexCommand>
{
    private static readonly EnumerationOptions FileEnumerationOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true
    };

    private readonly IServiceScopeFactory scopeFactory;
    private readonly ILogger<BuildIndexCommandHandler> logger;

    public BuildIndexCommandHandler(IServiceScopeFactory scopeFactory, ILogger<BuildIndexCommandHandler> logger)
    {
        this.scopeFactory = scopeFactory;
        this.logger = logger;
    }

    public async Task Handle(BuildIndexCommand request, CancellationToken cancellationToken)
    {
        await StartReadingFilesAsync(request.SourceDirectory, cancellationToken);
    }

    private async Task StartReadingFilesAsync(string sourceDirectory, CancellationToken stoppingToken)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(1000)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = false
        });
        var writer = channel.Writer;
        var extractorTasks = InitFileDataExtractors(channel, stoppingToken);
        var directory = sourceDirectory;

        var producerTask = Task.Run(() => ProducerTask(writer, directory, stoppingToken), stoppingToken);

        await Task.WhenAll(producerTask, Task.WhenAll(extractorTasks));
    }

    private async Task ProducerTask(ChannelWriter<string> writer, string directory, CancellationToken stoppingToken)
    {
        logger.LogInformation("ProducerTasks started");
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(directory, "*", FileEnumerationOptions))
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    logger.LogInformation("CancellationRequested");
                    break;
                }

                await writer.WriteAsync(filePath, stoppingToken);
            }
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private IEnumerable<Task> InitFileDataExtractors(Channel<string> channel, CancellationToken stoppingToken)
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
            var counter = 0L;
            logger.LogInformation("Data Extractor Thread {TaskId} started", taskId);
            while (await channel.Reader.WaitToReadAsync(stoppingToken))
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    logger.LogInformation("CancellationRequested stopping thread {TaskId}", taskId);
                    break;
                }

                if (channel.Reader.TryRead(out var filePath))
                {
                    if (await ProcessFileAsync(filePath, stoppingToken))
                    {
                        counter++;
                    }
                }
            }

            logger.LogInformation("Data Extractor Thread {TaskId} finished, inserted {Counter} records", taskId,
                counter);
        }
    }

    private async Task<bool> ProcessFileAsync(string filePath, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var id = await mediator.Send(new ExtractDataFromFileCommand { FilePath = filePath }, stoppingToken);
            return id != Guid.Empty;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to process file {FilePath}, skipping", filePath);
            return false;
        }
    }
}