using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Organizer.Application.Services;

namespace PhotoLib.Organizer.Application.Tests.Services;

public sealed class IndexBuilderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "photolib-tests-" + Guid.NewGuid());

    public IndexBuilderTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sub", "deeper"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task BuildIndexAsync_ScansSubdirectoriesAndContinuesWhenAFileFails()
    {
        var failing = CreateFile("a.jpg");
        var nested = CreateFile(Path.Combine("sub", "b.jpg"));
        var deeplyNested = CreateFile(Path.Combine("sub", "deeper", "c.txt"));

        var processed = new ConcurrentBag<string>();
        var disposedScopes = 0;
        var services = new ServiceCollection();
        services.AddScoped<IPhotoFileIndexer>(_ =>
        {
            var indexer = new Mock<IPhotoFileIndexer>();
            indexer.As<IDisposable>().Setup(x => x.Dispose()).Callback(() => Interlocked.Increment(ref disposedScopes));
            indexer
                .Setup(x => x.IndexFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns<string, CancellationToken>((path, _) =>
                {
                    processed.Add(path);
                    return path == failing
                        ? throw new IOException("file is locked")
                        : Task.FromResult(Guid.NewGuid());
                });
            return indexer.Object;
        });
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var sut = new IndexBuilder(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<IndexBuilder>.Instance);

        await sut.BuildIndexAsync(_root, CancellationToken.None);

        Assert.Equal(new[] { failing, nested, deeplyNested }.Order(), processed.Order());
        Assert.Equal(3, disposedScopes);
    }

    private string CreateFile(string relativePath)
    {
        var path = Path.Combine(_root, relativePath);
        File.WriteAllText(path, "content");
        return path;
    }
}
