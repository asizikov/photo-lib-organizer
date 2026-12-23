#:package Microsoft.Data.Sqlite@11.0.1
#:package NetTopologySuite@2.6.0
#:package NetTopologySuite.IO.GeoPackage@2.0.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.IO;

const string usage = """
    Usage:
      dotnet run --file .\tools\map-location.cs -- <natural-earth.gpkg> <latitude> <longitude>
      dotnet run --file .\tools\map-location.cs -- <natural-earth.gpkg> --photo-index <photolib-organizer.db>
      dotnet run --file .\tools\map-location.cs -- <natural-earth.gpkg> --photo-index <photolib-organizer.db> --apply <backup.db>
    """;

if (args is ["--help"] or ["-h"])
{
    Console.WriteLine(usage);
    return 0;
}

var batch = args is [_, "--photo-index", _];
var apply = args is [_, "--photo-index", _, "--apply", _];
double latitude = 0, longitude = 0;
if (!apply && !batch && !(args.Length == 3 &&
        TryCoordinate(args[1], 90, out latitude) && TryCoordinate(args[2], 180, out longitude)))
{
    Console.Error.WriteLine("Supply a photo index or valid latitude and longitude in decimal degrees.");
    Console.Error.WriteLine(usage);
    return 2;
}

try
{
    var geoFile = new DatabaseSnapshot(args[0]);
    var photoFile = batch ? new DatabaseSnapshot(args[2]) : null;
    using var geoDb = geoFile.Connect();
    geoDb.Open();
    var places = new PlaceLookup(geoDb);
    geoFile.Verify();

    if (apply)
    {
        Backfill(args[2], args[4], places);
        return 0;
    }

    var json = PlaceJsonContext.Default.PlaceResult;
    if (photoFile is null)
    {
        Console.WriteLine(JsonSerializer.Serialize(places.Resolve(latitude, longitude), json));
        return 0;
    }

    using var photos = photoFile.Connect();
    photos.Open();
    foreach (var place in ReadLocations(photos, places))
        Console.WriteLine(JsonSerializer.Serialize(place, json));
    photoFile.Verify();
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException or ArgumentException)
{
    Console.Error.WriteLine($"Location lookup failed: {ex.Message}");
    return 1;
}

static bool TryCoordinate(string value, double limit, out double coordinate) =>
    double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out coordinate)
    && coordinate >= -limit && coordinate <= limit;

static IEnumerable<PlaceResult> ReadLocations(SqliteConnection photos, PlaceLookup places,
    SqliteTransaction? transaction = null)
{
    using var command = photos.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = $"""
        SELECT Latitude, Longitude, COUNT(*)
        FROM PhotoFiles
        WHERE Latitude BETWEEN -90 AND 90 AND Longitude BETWEEN -180 AND 180
        {(transaction is null ? "" : "AND NULLIF(trim(Location), '') IS NULL")}
        GROUP BY Latitude, Longitude
        ORDER BY Latitude, Longitude
        """;
    using var rows = command.ExecuteReader();
    while (rows.Read())
        yield return places.Resolve(rows.GetDouble(0), rows.GetDouble(1), rows.GetInt64(2));
}

static void Backfill(string indexPath, string backupPath, PlaceLookup places)
{
    indexPath = Path.GetFullPath(indexPath);
    backupPath = Path.GetFullPath(backupPath);
    string[] reservedPaths = [indexPath, indexPath + "-wal", indexPath + "-shm", indexPath + "-journal"];
    if (reservedPaths.Contains(backupPath, StringComparer.OrdinalIgnoreCase))
        throw new ArgumentException("The backup path must differ from the photo index and its SQLite sidecars.");

    using var photos = OpenDatabase(indexPath, SqliteOpenMode.ReadWrite);
    using var transaction = photos.BeginTransaction(deferred: false);
    var matches = ReadLocations(photos, places, transaction).Where(place => place.Country is not null).ToList();
    if (matches.Count == 0)
    {
        Console.WriteLine("No blank locations matched. Nothing changed.");
        return;
    }

    using var command = photos.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = """
        CREATE TEMP TABLE LocationMatches (
            Latitude REAL, Longitude REAL, Label TEXT NOT NULL,
            PRIMARY KEY (Latitude, Longitude)
        ) WITHOUT ROWID
        """;
    command.ExecuteNonQuery();
    command.CommandText = "INSERT INTO temp.LocationMatches VALUES ($latitude, $longitude, $label)";
    var latitude = command.Parameters.Add("$latitude", SqliteType.Real);
    var longitude = command.Parameters.Add("$longitude", SqliteType.Real);
    var label = command.Parameters.Add("$label", SqliteType.Text);
    foreach (var match in matches)
    {
        var areas = new[] { match.Region, match.ParentRegion, match.Country }
            .OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (match.NearbyCity?.Trim() is { Length: > 0 } city && !areas.Contains(city, StringComparer.OrdinalIgnoreCase))
            areas.Insert(0, $"Near {city}");
        var text = string.Join(", ", areas);
        if (text.Length is 0 or > 500)
            throw new InvalidDataException("A location label is empty or exceeds 500 characters.");
        latitude.Value = match.Latitude;
        longitude.Value = match.Longitude;
        label.Value = text;
        command.ExecuteNonQuery();
    }

    // Use a separate reader to back up the pre-update state while the writer holds the lock.
    using (File.Open(backupPath, FileMode.CreateNew)) { }
    try
    {
        using var source = OpenDatabase(indexPath, SqliteOpenMode.ReadOnly);
        using var backup = OpenDatabase(backupPath, SqliteOpenMode.ReadWrite);
        source.BackupDatabase(backup);
    }
    catch
    {
        File.Delete(backupPath);
        throw;
    }

    command.Parameters.Clear();
    command.CommandText = """
        UPDATE main.PhotoFiles AS photo SET Location = match.Label
        FROM temp.LocationMatches AS match
        WHERE photo.Latitude = match.Latitude AND photo.Longitude = match.Longitude
          AND NULLIF(trim(photo.Location), '') IS NULL
        """;
    var changed = command.ExecuteNonQuery();
    if (changed != matches.Sum(match => match.PhotoCount))
        throw new InvalidDataException("The update did not affect exactly the matched photos.");
    transaction.Commit();
    Console.WriteLine($"Filled {changed:N0} photo locations. Backup: {backupPath}");
}

static SqliteConnection OpenDatabase(string path, SqliteOpenMode mode)
{
    var connection = new SqliteConnection(new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = mode,
        Pooling = false
    }.ToString());
    try
    {
        connection.Open();
        return connection;
    }
    catch
    {
        connection.Dispose();
        throw;
    }
}

sealed class DatabaseSnapshot
{
    private readonly string path;
    private readonly (long Length, DateTime LastWriteUtc) original;

    public DatabaseSnapshot(string file)
    {
        path = Path.GetFullPath(file);
        original = FileState();
        Verify();
    }

    public SqliteConnection Connect() => new(new SqliteConnectionStringBuilder
    {
        DataSource = new UriBuilder { Scheme = "file", Host = "", Path = path, Query = "immutable=1" }.Uri.AbsoluteUri,
        Mode = SqliteOpenMode.ReadOnly,
        Pooling = false
    }.ToString());

    public void Verify()
    {
        // Immutable connections do not write WAL sidecars and must not ignore pending changes.
        if (new FileInfo(path + "-wal") is { Exists: true, Length: > 0 } ||
            new FileInfo(path + "-journal") is { Exists: true, Length: > 0 })
            throw new IOException($"Close other database users and checkpoint or recover '{path}' before retrying.");
        if (FileState() != original)
            throw new IOException($"'{path}' changed during lookup. Stop other database users and retry.");
    }

    private (long Length, DateTime LastWriteUtc) FileState()
    {
        var info = new FileInfo(path);
        return (info.Length, info.LastWriteTimeUtc);
    }
}

sealed class PlaceLookup
{
    private const double MaxCityDistanceKm = 50;
    private readonly GeoPackageGeoReader geometryReader = new() { HandleSRID = true };
    private readonly STRtree<Boundary> countries;
    private readonly STRtree<Boundary> regions;
    private readonly ILookup<string, City> cities;

    public PlaceLookup(SqliteConnection connection)
    {
        countries = LoadBoundaries(connection, "ne_10m_admin_0_countries");
        regions = LoadBoundaries(connection, "ne_10m_admin_1_states_provinces", includeParentRegion: true);
        cities = LoadCities(connection).ToLookup(city => city.CountryCode, StringComparer.Ordinal);
    }

    public PlaceResult Resolve(double latitude, double longitude, long? photoCount = null)
    {
        var point = GeometryFactory.Default.CreatePoint(new Coordinate(longitude, latitude));
        var country = FindBoundary(countries, point);
        var region = country is null ? null : FindBoundary(regions, point, country.CountryCode);

        City? nearest = null;
        var distance = MaxCityDistanceKm;
        if (country is not null)
        {
            foreach (var city in cities[country.CountryCode])
            {
                var candidate = DistanceKm(latitude, longitude, city.Latitude, city.Longitude);
                if (candidate > distance || (candidate == distance && nearest is not null))
                    continue;

                distance = candidate;
                nearest = city;
            }
        }

        return new PlaceResult(latitude, longitude, country?.Name, region?.Name, region?.ParentRegion, nearest?.Name,
            nearest is null ? null : Math.Round(distance, 1), photoCount);
    }

    private static Boundary? FindBoundary(STRtree<Boundary> index, Point point, string? countryCode = null)
    {
        Boundary? match = null;
        foreach (var boundary in index.Query(point.EnvelopeInternal))
        {
            if ((countryCode != null && boundary.CountryCode != countryCode) || !boundary.Shape.Covers(point))
                continue;
            if (match is not null && (match.CountryCode != boundary.CountryCode ||
                    match.Name != boundary.Name || match.ParentRegion != boundary.ParentRegion))
                return null;

            match = boundary;
        }
        return match;
    }

    private STRtree<Boundary> LoadBoundaries(SqliteConnection connection, string table, bool includeParentRegion = false)
    {
        var parentRegion = includeParentRegion ? "NULLIF(trim(region), '')" : "NULL";
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT name, adm0_a3, geom, {parentRegion} FROM {table}
            WHERE name IS NOT NULL AND adm0_a3 IS NOT NULL AND geom IS NOT NULL
            """;
        using var rows = command.ExecuteReader();
        var index = new STRtree<Boundary>();
        while (rows.Read())
        {
            var shape = ReadGeometry(rows, table);
            if (!shape.IsEmpty)
            {
                var parent = rows.IsDBNull(3) ? null : rows.GetString(3);
                index.Insert(shape.EnvelopeInternal,
                    new Boundary(rows.GetString(0), rows.GetString(1), parent, PreparedGeometryFactory.Prepare(shape)));
            }
        }
        return index;
    }

    private IEnumerable<City> LoadCities(SqliteConnection connection)
    {
        const string table = "ne_10m_populated_places";
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT name, adm0_a3, geom FROM {table}
            WHERE name IS NOT NULL AND adm0_a3 IS NOT NULL AND geom IS NOT NULL
            ORDER BY name, fid
            """;
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            if (ReadGeometry(rows, table) is not Point point)
                throw new InvalidDataException($"Expected point geometry in {table}.");
            if (!point.IsEmpty)
                yield return new City(rows.GetString(0), rows.GetString(1), point.Y, point.X);
        }
    }

    private Geometry ReadGeometry(SqliteDataReader rows, string table)
    {
        var geometry = geometryReader.Read(rows.GetFieldValue<byte[]>(2));
        if (geometry.SRID != 4326)
            throw new InvalidDataException($"Expected WGS 84 coordinates in {table}.");
        return geometry;
    }

    private static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double radians = Math.PI / 180;
        var lat = Math.Sin((lat2 - lat1) * radians / 2);
        var lon = Math.Sin((lon2 - lon1) * radians / 2);
        var a = lat * lat + Math.Cos(lat1 * radians) * Math.Cos(lat2 * radians) * lon * lon;
        return 2 * 6371 * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    private sealed record Boundary(string Name, string CountryCode, string? ParentRegion, IPreparedGeometry Shape);
    private sealed record City(string Name, string CountryCode, double Latitude, double Longitude);
}

sealed record PlaceResult(double Latitude, double Longitude, string? Country, string? Region,
    string? ParentRegion, string? NearbyCity, double? DistanceKm, long? PhotoCount);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PlaceResult))]
partial class PlaceJsonContext : JsonSerializerContext;
