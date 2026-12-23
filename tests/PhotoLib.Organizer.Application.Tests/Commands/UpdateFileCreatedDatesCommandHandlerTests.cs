using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Organizer.Application.Commands;
using Organizer.Domain.Entities;
using Organizer.Infrastructure.Persistence;

namespace PhotoLib.Organizer.Application.Tests.Commands;

public sealed class UpdateFileCreatedDatesCommandHandlerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "photolib-tests-" + Guid.NewGuid());

    public UpdateFileCreatedDatesCommandHandlerTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Handle_PersistsFileCreatedAndSkipsFilesThatFail()
    {
        var photoTaken = new DateTime(2020, 1, 2, 3, 4, 5);
        var existingPath = Path.Combine(_root, "photo.jpg");
        File.WriteAllText(existingPath, "content");
        var existing = new PhotoFile { Id = Guid.NewGuid(), FilePath = existingPath, PhotoTaken = photoTaken };
        var missing = new PhotoFile
        {
            Id = Guid.NewGuid(), FilePath = Path.Combine(_root, "deleted.jpg"), PhotoTaken = photoTaken
        };

        var services = new ServiceCollection();
        var databaseName = Guid.NewGuid().ToString();
        services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.PhotoFiles.AddRange(existing, missing);
            await context.SaveChangesAsync();
        }

        var sut = new UpdateFileCreatedDatesCommandHandler(provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<UpdateFileCreatedDatesCommandHandler>.Instance);

        await sut.Handle(new UpdateFileCreatedDatesCommand(), CancellationToken.None);

        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var updated = await context.PhotoFiles.SingleAsync(x => x.Id == existing.Id);
            var skipped = await context.PhotoFiles.SingleAsync(x => x.Id == missing.Id);
            Assert.Equal(photoTaken, updated.FileCreated);
            Assert.Null(skipped.FileCreated);
        }
    }
}
