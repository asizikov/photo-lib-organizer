using Microsoft.Extensions.Logging;

namespace Organizer.Application.Services;

internal sealed class FileProcessingProgress(ILogger logger, string phase, int batchSize)
{
    private readonly object gate = new();

    public long Processed { get; private set; }

    public void Advance(int count = 1)
    {
        lock (gate)
        {
            var previousBatch = Processed / batchSize;
            Processed += count;
            if (Processed / batchSize > previousBatch)
                logger.LogInformation("{Phase} progress: {Processed} files processed", phase, Processed);
        }
    }
}
