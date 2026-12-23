using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Organizer.Application.Persistence;

internal sealed class SqliteDatabase(IServiceScopeFactory scopeFactory)
{
    internal static string GetConnectionString(IConfiguration configuration) =>
        configuration.GetConnectionString("PhotolibOrganizerDb") ?? new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(AppContext.BaseDirectory, "photolib-organizer.db"),
            DefaultTimeout = 30
        }.ToString();

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database;
        await database.MigrateAsync(cancellationToken);
        await database.OpenConnectionAsync(cancellationToken);

        // The date updater streams rows on one connection while workers write on others.
        await using var command = database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA journal_mode = WAL;";
        var mode = await command.ExecuteScalarAsync(cancellationToken);
        if (mode is not string journalMode || !journalMode.Equals("wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The photo index requires WAL journal mode, but SQLite returned '{mode}'.");
        }
    }
}
