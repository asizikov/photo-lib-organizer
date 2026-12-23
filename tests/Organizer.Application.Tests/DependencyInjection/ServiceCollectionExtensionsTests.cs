using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;
using Organizer.Application.DependencyInjection;
using Organizer.Application.Persistence;
using Organizer.Application.Services;

namespace Organizer.Application.Tests.DependencyInjection;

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
                ["ConnectionStrings:PhotolibOrganizerDb"] = "Server=unused;Database=unused",
                [$"{OrganizerOptions.Key}:MaxDegreeOfParallelism"] = "3"
            }))
            .ConfigureServices((context, services) => services.AddApplication(context.Configuration))
            .Build();
        var provider = host.Services;

        Assert.IsType<WorkflowService>(Assert.Single(provider.GetServices<IHostedService>()));
        Assert.NotNull(provider.GetRequiredService<IIndexBuilder>());
        Assert.NotNull(provider.GetRequiredService<IFileCreatedDateUpdater>());
        Assert.Equal(3, provider.GetRequiredService<IOptions<OrganizerOptions>>().Value.MaxDegreeOfParallelism);
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IPhotoFileIndexer>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IPhotoFileStore>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ApplicationDbContext>());

        await using var scope = provider.CreateAsyncScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IPhotoFileIndexer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IPhotoFileStore>());
        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var otherScope = provider.CreateAsyncScope();
        Assert.NotSame(dbContext, otherScope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
