using Microsoft.EntityFrameworkCore;
using Organizer.Application.Persistence;

namespace Organizer.Application.Tests.Persistence;

public class ApplicationDbContextFactoryTests
{
    [Fact]
    public void CreateDbContext_DiscoversExistingMigrationsWithNoPendingModelChanges()
    {
        using var context = new ApplicationDbContextFactory().CreateDbContext([]);

        Assert.Equal(
            ["20230108110752_CreateOrganizerDB", "20230109174106_AddLatLongLocation"],
            context.Database.GetMigrations());
        Assert.False(context.Database.HasPendingModelChanges());
    }
}
