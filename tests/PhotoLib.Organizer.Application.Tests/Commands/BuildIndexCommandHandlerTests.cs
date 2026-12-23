using System.Collections.Concurrent;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Organizer.Application.Commands;

namespace PhotoLib.Organizer.Application.Tests.Commands;

public sealed class BuildIndexCommandHandlerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "photolib-tests-" + Guid.NewGuid());

    public BuildIndexCommandHandlerTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sub", "deeper"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Handle_ScansSubdirectoriesAndContinuesWhenAFileFails()
    {
        var failing = CreateFile("a.jpg");
        var nested = CreateFile(Path.Combine("sub", "b.jpg"));
        var deeplyNested = CreateFile(Path.Combine("sub", "deeper", "c.txt"));

        var processed = new ConcurrentBag<string>();
        var disposedScopes = 0;
        var services = new ServiceCollection();
        services.AddScoped<IMediator>(_ =>
        {
            var mediator = new Mock<IMediator>();
            mediator.As<IDisposable>().Setup(x => x.Dispose()).Callback(() => Interlocked.Increment(ref disposedScopes));
            mediator
                .Setup(x => x.Send(It.IsAny<ExtractDataFromFileCommand>(), It.IsAny<CancellationToken>()))
                .Returns<ExtractDataFromFileCommand, CancellationToken>((command, _) =>
                {
                    processed.Add(command.FilePath);
                    return command.FilePath == failing
                        ? throw new IOException("file is locked")
                        : Task.FromResult(Guid.NewGuid());
                });
            return mediator.Object;
        });
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var sut = new BuildIndexCommandHandler(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<BuildIndexCommandHandler>.Instance);

        await sut.Handle(new BuildIndexCommand { SourceDirectory = _root }, CancellationToken.None);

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
