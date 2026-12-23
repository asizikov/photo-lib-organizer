using System.Threading.Channels;

namespace Organizer.Application.Services;

/// <summary>
/// Connects parallel producers to a single writer that persists items in fixed-size batches.
/// </summary>
public static class BatchPipeline
{
    /// <param name="produce">Runs the producers; each produced item is written to the channel.</param>
    /// <param name="writeBatch">Persists one batch atomically. Must not keep a reference to the list.</param>
    /// <param name="onItemFailed">Called for an item that still fails when its failed batch is retried item by item.</param>
    /// <remarks>
    /// Cancellation stops the writer before its next batch; buffered items that were not written are dropped.
    /// If the writer fails, the producers are cancelled and the writer's exception is rethrown.
    /// </remarks>
    public static async Task RunAsync<T>(
        Func<ChannelWriter<T>, CancellationToken, Task> produce,
        Func<IReadOnlyList<T>, CancellationToken, Task> writeBatch,
        Action<T, Exception> onItemFailed,
        int batchSize,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var channel = Channel.CreateBounded<T>(new BoundedChannelOptions(batchSize * 2)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        var consumer = ConsumeAsync(channel.Reader, writeBatch, onItemFailed, batchSize, linked);
        try
        {
            await produce(channel.Writer, linked.Token);
            channel.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            channel.Writer.TryComplete(ex);
            // Surface the writer's failure if that is what cancelled the producers.
            await consumer;
            throw;
        }

        await consumer;
    }

    private static async Task ConsumeAsync<T>(
        ChannelReader<T> reader,
        Func<IReadOnlyList<T>, CancellationToken, Task> writeBatch,
        Action<T, Exception> onItemFailed,
        int batchSize,
        CancellationTokenSource linked)
    {
        // Yield so the producers start without waiting for the first read.
        await Task.Yield();
        try
        {
            var batch = new List<T>(batchSize);
            while (await reader.WaitToReadAsync(linked.Token))
            {
                while (reader.TryRead(out var item))
                {
                    batch.Add(item);
                    if (batch.Count == batchSize)
                    {
                        await WriteAsync(batch, writeBatch, onItemFailed, linked.Token);
                        batch.Clear();
                    }
                }
            }

            if (batch.Count > 0)
            {
                await WriteAsync(batch, writeBatch, onItemFailed, linked.Token);
            }
        }
        catch
        {
            await linked.CancelAsync();
            throw;
        }
    }

    private static async Task WriteAsync<T>(
        List<T> batch,
        Func<IReadOnlyList<T>, CancellationToken, Task> writeBatch,
        Action<T, Exception> onItemFailed,
        CancellationToken cancellationToken)
    {
        if (batch.Count > 1)
        {
            try
            {
                await writeBatch(batch, cancellationToken);
                return;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Fall through and retry item by item to isolate the failing item.
            }
        }

        foreach (var item in batch)
        {
            try
            {
                await writeBatch([item], cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                onItemFailed(item, ex);
            }
        }
    }
}
