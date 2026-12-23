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
    [Theory]
    [InlineData("MaxDegreeOfParallelism", "0", "MaxDegreeOfParallelism must be greater than zero.")]
    [InlineData("WriteBatchSize", "0", "WriteBatchSize must be greater than zero.")]
    [InlineData("DirectoriesToProcess:0", " ", "DirectoriesToProcess must not contain blank paths.")]
    public async Task AddApplication_RejectsInvalidOrganizerOptionsAtStartup(string key, string value, string error)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{OrganizerOptions.Key}:{key}"] = value
        });
        builder.Services.AddApplication(builder.Configuration);
        using var host = builder.Build();

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains(error, exception.Message);
    }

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
                ["ConnectionStrings:PhotolibOrganizerDb"] = "Data Source=unused.db",
                [$"{OrganizerOptions.Key}:MaxDegreeOfParallelism"] = "3"
            }))
            .ConfigureServices((context, services) => services.AddApplication(context.Configuration))
            .Build();
        var provider = host.Services;

        Assert.Single(provider.GetServices<IHostedService>().OfType<WorkflowService>());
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
