using System.Collections.Concurrent;
using Organizer.Application.Services;

namespace Organizer.Application.Tests.Services;

public class BatchPipelineTests
{
    [Fact]
    public async Task RunAsync_WritesFullBatchesThenTheRemainder()
    {
        var batches = new List<int[]>();

        await BatchPipeline.RunAsync<int>(
            ProduceAsync(Enumerable.Range(0, 7)),
            (batch, _) =>
            {
                batches.Add([.. batch]);
                return Task.CompletedTask;
            },
            (_, ex) => throw ex,
            batchSize: 3,
            CancellationToken.None);

        Assert.Equal([3, 3, 1], batches.Select(batch => batch.Length));
        Assert.Equal(Enumerable.Range(0, 7), batches.SelectMany(batch => batch).Order());
    }

    [Fact]
    public async Task RunAsync_WhenABatchFails_RetriesItemByItemAndKeepsTheOtherItems()
    {
        var written = new List<int>();
        var failed = new List<int>();

        await BatchPipeline.RunAsync<int>(
            ProduceAsync(Enumerable.Range(0, 4)),
            (batch, _) =>
            {
                if (batch.Contains(2))
                {
                    throw new InvalidOperationException("bad row");
                }

                written.AddRange(batch);
                return Task.CompletedTask;
            },
            (item, _) => failed.Add(item),
            batchSize: 4,
            CancellationToken.None);

        Assert.Equal([0, 1, 3], written.Order());
        Assert.Equal([2], failed);
    }

    [Fact]
    public async Task RunAsync_WhenCancelled_DoesNotWriteThePendingPartialBatch()
    {
        using var cancellation = new CancellationTokenSource();
        var batches = new ConcurrentQueue<int[]>();
        var produced = 0;

        var run = BatchPipeline.RunAsync<int>(
            async (writer, token) =>
            {
                for (var i = 0; ; i++)
                {
                    await writer.WriteAsync(i, token);
                    if (Interlocked.Increment(ref produced) == 5)
                    {
                        await cancellation.CancelAsync();
                    }
                }
            },
            (batch, token) =>
            {
                token.ThrowIfCancellationRequested();
                batches.Enqueue([.. batch]);
                return Task.CompletedTask;
            },
            (_, ex) => throw ex,
            batchSize: 4,
            cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.All(batches, batch => Assert.Equal(4, batch.Length));
    }

    [Fact]
    public async Task RunAsync_WhenTheWriterFails_CancelsProducersAndRethrowsTheWriterError()
    {
        var producerCancelled = false;

        var exception = await Assert.ThrowsAsync<IOException>(() => BatchPipeline.RunAsync<int>(
            async (writer, token) =>
            {
                try
                {
                    for (var i = 0; ; i++)
                    {
                        await writer.WriteAsync(i, token);
                    }
                }
                catch (OperationCanceledException)
                {
                    producerCancelled = true;
                    throw;
                }
            },
            (_, token) => token.IsCancellationRequested ? Task.CompletedTask : throw new IOException("disk full"),
            (_, ex) => throw ex,
            batchSize: 1,
            CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Equal("disk full", exception.Message);
        Assert.True(producerCancelled);
    }

    private static Func<System.Threading.Channels.ChannelWriter<int>, CancellationToken, Task> ProduceAsync(
        IEnumerable<int> items) =>
        async (writer, token) =>
        {
            foreach (var item in items)
            {
                await writer.WriteAsync(item, token);
            }
        };
}
