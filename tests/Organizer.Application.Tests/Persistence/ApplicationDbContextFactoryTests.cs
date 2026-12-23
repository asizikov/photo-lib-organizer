using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Organizer.Application.Persistence;

namespace Organizer.Application.Tests.Persistence;

public class ApplicationDbContextFactoryTests
{
    [Fact]
    public void CreateDbContext_AppliesJsonEnvironmentAndCommandLineOverSqlExpressFallback()
    {
        const string envKey = "ConnectionStrings__PhotolibOrganizerDb";
        const string setting = "ConnectionStrings:PhotolibOrganizerDb";
        var previousValue = Environment.GetEnvironmentVariable(envKey);
        var directory = Directory.CreateTempSubdirectory("organizer-factory-");

        try
        {
            var factory = new ApplicationDbContextFactory();
            var args = new[] { "--contentRoot", directory.FullName, "--environment", "Production" };
            Environment.SetEnvironmentVariable(envKey, null);
            using var fallback = factory.CreateDbContext(args);
            Assert.Equal(@".\SQLEXPRESS",
                new SqlConnectionStringBuilder(fallback.Database.GetConnectionString()).DataSource);

            File.WriteAllText(Path.Combine(directory.FullName, "appsettings.json"),
                """{"ConnectionStrings":{"PhotolibOrganizerDb":"Server=unused;Database=json"}}""");
            using var json = factory.CreateDbContext(args);
            Assert.Equal("json", GetDatabaseName(json));

            Environment.SetEnvironmentVariable(envKey, "Server=unused;Database=environment");
            using var environment = factory.CreateDbContext(args);
            Assert.Equal("environment", GetDatabaseName(environment));

            using var commandLine = factory.CreateDbContext([.. args, $"--{setting}", "Server=unused;Database=cli"]);
            Assert.Equal("cli", GetDatabaseName(commandLine));
        }
        finally
        {
            Environment.SetEnvironmentVariable(envKey, previousValue);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void CreateDbContext_DiscoversExistingMigrationsWithNoPendingModelChanges()
    {
        using var context = new ApplicationDbContextFactory().CreateDbContext([]);

        Assert.Equal(
            ["20230108110752_CreateOrganizerDB", "20230109174106_AddLatLongLocation"],
            context.Database.GetMigrations());
        Assert.False(context.Database.HasPendingModelChanges());
    }

    private static string GetDatabaseName(ApplicationDbContext context) =>
        new SqlConnectionStringBuilder(context.Database.GetConnectionString()).InitialCatalog;
}
