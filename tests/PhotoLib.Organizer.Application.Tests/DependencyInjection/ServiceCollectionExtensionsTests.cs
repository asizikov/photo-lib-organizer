using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Organizer.Application.Commands;
using Organizer.Application.DependencyInjection;
using Organizer.Infrastructure.Persistence;

namespace PhotoLib.Organizer.Application.Tests.DependencyInjection;

public class ServiceCollectionExtensionsTests
{
    [Fact]
    public async Task AddApplication_WorkflowHandlersResolveFromRootAndDbContextIsScoped()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PhotolibOrganizerDb"] = "Server=unused;Database=unused"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication(configuration);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        Assert.NotNull(provider.GetRequiredService<IRequestHandler<BuildIndexCommand>>());
        Assert.NotNull(provider.GetRequiredService<IRequestHandler<UpdateFileCreatedDatesCommand>>());

        await using var scope = provider.CreateAsyncScope();
        Assert.Same(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>());
    }
}
