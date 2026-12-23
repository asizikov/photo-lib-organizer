using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Organizer.Application.Configuration;
using Organizer.Application.Services;

namespace Organizer.Application.Tests.Services;

public sealed class IndexBuilderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "photolib-tests-" + Guid.NewGuid());

    public IndexBuilderTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sub", "deeper"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task BuildIndexAsync_ScansOnlySupportedPhotosAndContinuesWhenAFileFails()
    {
        var failing = CreateFile("a.jpg");
        var nested = CreateFile(Path.Combine("sub", "b.jpg"));
        var deeplyNested = CreateFile(Path.Combine("sub", "deeper", "c.JPEG"));
        CreateFile(Path.Combine("sub", "thumbnail.ithmb"));
        CreateFile("no-extension");

        var processed = new ConcurrentBag<string>();
        var disposedScopes = 0;
        var services = new ServiceCollection();
        services.AddScoped<IPhotoFileIndexer>(_ =>
        {
            var indexer = new Mock<IPhotoFileIndexer>();
            indexer.As<IDisposable>().Setup(x => x.Dispose()).Callback(() => Interlocked.Increment(ref disposedScopes));
            indexer
                .Setup(x => x.IndexFileAsync(It.IsAny<string>(), null, It.IsAny<CancellationToken>()))
                .Returns<string, StoredFileState?, CancellationToken>((path, _, _) =>
                {
                    processed.Add(path);
                    return path == failing
                        ? throw new IOException("file is locked")
                        : Task.FromResult(new IndexedFile(IndexOutcome.Unchanged));
                });
            return indexer.Object;
        });
        services.AddScoped(_ => EmptyStore());
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var sut = new IndexBuilder(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<IndexBuilder>.Instance, Options.Create(new OrganizerOptions()));

        var result = await sut.BuildIndexAsync([_root], CancellationToken.None);

        Assert.Equal(new IndexRunResult(New: 0, Updated: 0, Unchanged: 2, Failed: 1, Pruned: 0), result);
        Assert.Equal(new[] { failing, nested, deeplyNested }.Order(), processed.Order());
        Assert.Equal(3, disposedScopes);
    }

    [Fact]
    public async Task BuildIndexAsync_UsesConfiguredParallelismAndCancelsInFlightWork()
    {
        const int parallelism = 2;
        for (var i = 0; i < 6; i++)
        {
            CreateFile($"{i}.jpg");
        }

        using var cancellation = new CancellationTokenSource();
        var started = 0;
        var workersReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var indexer = new Mock<IPhotoFileIndexer>();
        indexer.Setup(x => x.IndexFileAsync(It.IsAny<string>(), It.IsAny<StoredFileState?>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, StoredFileState? _, CancellationToken token) =>
            {
                if (Interlocked.Increment(ref started) == parallelism)
                {
                    workersReady.SetResult();
                }

                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return new IndexedFile(IndexOutcome.Unchanged);
            });
        var services = new ServiceCollection()
            .AddScoped<IPhotoFileIndexer>(_ => indexer.Object)
            .AddScoped(_ => EmptyStore());
        await using var provider = services.BuildServiceProvider();
        var sut = new IndexBuilder(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<IndexBuilder>.Instance, Options.Create(new OrganizerOptions { MaxDegreeOfParallelism = parallelism }));

        var indexing = sut.BuildIndexAsync([_root], cancellation.Token);
        try
        {
            await workersReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => indexing.WaitAsync(TimeSpan.FromSeconds(5)));
        }

        Assert.Equal(parallelism, started);
    }

    private static IPhotoFileStore EmptyStore() =>
        Mock.Of<IPhotoFileStore>(store => store.LoadIndexAsync(It.IsAny<CancellationToken>()) ==
                                          Task.FromResult(new Dictionary<string, StoredFileState>()));

    private string CreateFile(string relativePath)
    {
        var path = Path.Combine(_root, relativePath);
        File.WriteAllText(path, "content");
        return path;
    }
}
