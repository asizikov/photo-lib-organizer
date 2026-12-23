using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Organizer.Application.DependencyInjection;
using Organizer.Application.Services;
using Organizer.Infrastructure.Persistence;

namespace PhotoLib.Organizer.Application.Tests.DependencyInjection;

public class ServiceCollectionExtensionsTests
{
    [Fact]
    public async Task AddApplication_ResolvesHostedWorkflowAndScopedFileServices()
    {
        using var host = new HostBuilder()
            .UseDefaultServiceProvider(options =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            })
            .ConfigureAppConfiguration(builder => builder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PhotolibOrganizerDb"] = "Server=unused;Database=unused"
            }))
            .ConfigureServices((context, services) => services.AddApplication(context.Configuration))
            .Build();
        var provider = host.Services;

        Assert.IsType<WorkflowService>(Assert.Single(provider.GetServices<IHostedService>()));
        Assert.NotNull(provider.GetRequiredService<IIndexBuilder>());
        Assert.NotNull(provider.GetRequiredService<IFileCreatedDateUpdater>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IPhotoFileIndexer>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IPhotoFileStore>());

        await using var scope = provider.CreateAsyncScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IPhotoFileIndexer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IPhotoFileStore>());
        Assert.Same(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>());
    }
}
