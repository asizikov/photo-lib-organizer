using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Organizer.Application.Persistence;

namespace Organizer.Application.Tests.Persistence;

public class ApplicationDbContextFactoryTests
{
    [Fact]
    public void CreateDbContext_AppliesJsonEnvironmentAndCommandLineOverSqliteFallback()
    {
        const string envKey = "ConnectionStrings__PhotolibOrganizerDb";
        const string setting = "ConnectionStrings:PhotolibOrganizerDb";
        var previousValue = Environment.GetEnvironmentVariable(envKey);
        var directory = Directory.CreateTempSubdirectory("organizer-factory-");

        try
        {
            var factory = new ApplicationDbContextFactory();
            string[] args = ["--contentRoot", directory.FullName, "--environment", "Production"];
            Environment.SetEnvironmentVariable(envKey, null);
            using var fallback = factory.CreateDbContext(args);
            Assert.True(fallback.Database.IsSqlite());
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "photolib-organizer.db"), GetDataSource(fallback));

            File.WriteAllText(Path.Combine(directory.FullName, "appsettings.json"),
                """{"ConnectionStrings":{"PhotolibOrganizerDb":"Data Source=json.db"}}""");
            using var json = factory.CreateDbContext(args);
            Assert.Equal("json.db", GetDataSource(json));

            Environment.SetEnvironmentVariable(envKey, "Data Source=environment.db");
            using var environment = factory.CreateDbContext(args);
            Assert.Equal("environment.db", GetDataSource(environment));

            using var commandLine = factory.CreateDbContext([.. args, $"--{setting}", "Data Source=cli.db"]);
            Assert.Equal("cli.db", GetDataSource(commandLine));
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

        Assert.Collection(context.Database.GetMigrations(),
            migration => Assert.EndsWith("_InitialSqlite", migration),
            migration => Assert.EndsWith("_AddLastWriteTimeUtc", migration));
        Assert.False(context.Database.HasPendingModelChanges());
    }

    private static string GetDataSource(ApplicationDbContext context) =>
        new SqliteConnectionStringBuilder(context.Database.GetConnectionString()).DataSource;
}
