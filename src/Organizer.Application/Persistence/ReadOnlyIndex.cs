using Microsoft.Data.Sqlite;

namespace Organizer.Application.Persistence;

internal sealed class ReadOnlyIndex
{
    private readonly string path;
    private readonly (long Length, DateTime LastWrite)? original;

    public ReadOnlyIndex(string connectionString)
    {
        var settings = new SqliteConnectionStringBuilder(connectionString);
        if (settings.Mode == SqliteOpenMode.Memory || string.IsNullOrWhiteSpace(settings.DataSource) ||
            settings.DataSource is ":memory:" ||
            settings.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Read-only commands require a plain SQLite file path in Data Source.");
        }

        path = Path.GetFullPath(settings.DataSource.Replace("|DataDirectory|",
            AppDomain.CurrentDomain.GetData("DataDirectory") as string ?? AppContext.BaseDirectory,
            StringComparison.OrdinalIgnoreCase));
        original = ReadFileState(path);
        VerifyUnchanged();

        // A regular read-only SQLite connection can create or write WAL shared-memory files.
        settings.DataSource = new UriBuilder { Scheme = Uri.UriSchemeFile, Host = "", Path = path, Query = "immutable=1" }
            .Uri.AbsoluteUri;
        settings.Mode = SqliteOpenMode.ReadOnly;
        settings.Cache = SqliteCacheMode.Private;
        settings.Pooling = false;
        ConnectionString = settings.ToString();
    }

    public bool Exists => original is not null;
    public string ConnectionString { get; }

    internal bool IsDatabasePath(string fullPath) => string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase);

    public void VerifyUnchanged()
    {
        if (ReadFileState(path + "-wal") is { Length: > 0 } || ReadFileState(path + "-journal") is { Length: > 0 })
        {
            throw new InvalidOperationException("The SQLite index has a pending journal or WAL. Close other index users " +
                "and let a writable SQLite connection recover or checkpoint the index before retrying.");
        }

        if (ReadFileState(path) != original)
            throw new InvalidOperationException("The SQLite index changed during a read-only command. Stop other index users and retry.");
    }

    private static (long Length, DateTime LastWrite)? ReadFileState(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            return (info.Length, info.LastWriteTimeUtc);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }
}
