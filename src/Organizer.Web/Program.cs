using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Organizer.Application.Persistence;
using Organizer.Web;

var builder = WebApplication.CreateBuilder(args);
var configuredConnection = builder.Configuration.GetConnectionString("PhotolibOrganizerDb");
if (string.IsNullOrWhiteSpace(configuredConnection))
{
    throw new InvalidOperationException("Set ConnectionStrings__PhotolibOrganizerDb to the existing SQLite photo index.");
}

var connection = new SqliteConnectionStringBuilder(configuredConnection);
if (connection.Mode == SqliteOpenMode.Memory || connection.DataSource is "" or ":memory:" ||
    connection.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException("PhotolibOrganizerDb must use a plain SQLite file path in Data Source.");
}

connection.DataSource = Path.GetFullPath(connection.DataSource);
if (!File.Exists(connection.DataSource))
{
    throw new FileNotFoundException("The photo index does not exist. Run the organizer's index command first.",
        connection.DataSource);
}

connection.Mode = SqliteOpenMode.ReadOnly;
builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection.ToString()));
builder.Services.AddScoped<PhotoQueries>();
builder.Services.AddScoped<PhotoMedia>();
builder.Services.AddRazorPages();

var app = builder.Build();
app.Use(async (context, next) =>
{
    var host = context.Request.Host.Host;
    if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
        !(host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
          IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address)))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers.CacheControl = "no-store";
    await next(context);
});
app.UseExceptionHandler("/Error");
app.UseStaticFiles();
app.MapRazorPages();

app.MapGet("/api/map/clusters", async ([AsParameters] MapViewport viewport, bool? previews, PhotoQueries photos,
    CancellationToken ct) =>
    viewport.IsValid ? Results.Ok(await photos.ClustersAsync(viewport, ct, previews is true))
        : Results.BadRequest("Invalid map bounds."));

app.MapGet("/api/map/files", async ([AsParameters] MapViewport viewport, int x, int y, int page, PhotoQueries photos,
    CancellationToken ct) =>
    viewport.IsValid && x is >= 0 and < MapViewport.Columns && y is >= 0 and < MapViewport.Rows && PhotoQueries.IsValidPage(page)
        ? Results.Ok(await photos.MapFilesAsync(viewport, x, y, page, ct))
        : Results.BadRequest("Invalid map bounds, cell, or page."));

app.MapGet("/photos/{id:guid}/preview", async (Guid id, PhotoQueries photos, PhotoMedia media, CancellationToken ct) =>
{
    var path = await photos.PathAsync(id, ct);
    return path is null ? Results.NotFound() : media.Preview(path);
});

app.Run();
