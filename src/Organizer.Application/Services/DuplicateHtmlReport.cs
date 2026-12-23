using System.Globalization;
using System.Text.Encodings.Web;

namespace Organizer.Application.Services;

internal static class DuplicateHtmlReport
{
    internal static async Task WriteAsync(TextWriter writer, IReadOnlyList<DuplicateFile> files, CancellationToken cancellationToken)
    {
        var groups = files.GroupBy(file => file.Hash, StringComparer.Ordinal)
            .Select(group => (Files: group, CopyCount: group.Count(), Reclaimable: ReclaimableBytes(group)))
            .OrderByDescending(group => group.Reclaimable)
            .ThenBy(group => group.Files.Key, StringComparer.Ordinal)
            .ToArray();

        await WriteAsync($$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>Duplicate photos report</title>
              <style>
                :root { color-scheme: light dark; }
                body { font: 1rem/1.5 system-ui, sans-serif; max-width: 72rem; margin: 2rem auto; padding: 0 1rem; }
                dt { font-weight: 600; }
                dd { margin: 0 0 .5rem; }
                section { margin-top: 2rem; }
                table { width: 100%; border-collapse: collapse; }
                th, td { border-bottom: 1px solid GrayText; padding: .4rem; text-align: left; vertical-align: top; }
                code { white-space: pre-wrap; overflow-wrap: anywhere; }
                .size { white-space: nowrap; }
              </style>
            </head>
            <body>
            <main>
              <h1>Duplicate photos report</h1>
              <dl>
                <dt>Duplicate groups</dt><dd>{{Number(groups.Length)}}</dd>
                <dt>Files in duplicate groups</dt><dd>{{Number(files.Count)}}</dd>
                <dt>Extra copies</dt><dd>{{Number(files.Count - groups.Length)}}</dd>
                <dt>Known reclaimable space</dt><dd>{{Size(groups.Sum(group => group.Reclaimable ?? 0))}}</dd>
              </dl>
            """);

        if (groups.Length == 0)
            await WriteAsync("  <p>No duplicates found.</p>");
        if (groups.Any(group => group.Reclaimable is null))
            await WriteAsync("  <p>Groups with unknown sizes are excluded from known reclaimable space.</p>");

        var encoder = HtmlEncoder.Default;
        foreach (var group in groups)
        {
            await WriteAsync($"""
                  <section>
                    <h2>Hash: <code>{encoder.Encode(group.Files.Key)}</code></h2>
                    <p>{Number(group.CopyCount)} copies; reclaimable space (wasted bytes): {Size(group.Reclaimable)}</p>
                    <table>
                      <thead><tr><th scope="col">Full path</th><th scope="col">Size</th></tr></thead>
                      <tbody>
                """);
            foreach (var file in group.Files)
            {
                await WriteAsync(
                    $"""        <tr><td><code>{encoder.Encode(file.Path)}</code></td><td class="size">{Size(file.Size)}</td></tr>""");
            }
            await WriteAsync("""
                      </tbody>
                    </table>
                  </section>
                """);
        }

        await WriteAsync("""
            </main>
            </body>
            </html>
            """);

        Task WriteAsync(string line) => writer.WriteLineAsync(line.AsMemory(), cancellationToken);
    }

    private static decimal? ReclaimableBytes(IEnumerable<DuplicateFile> files)
    {
        decimal total = 0;
        long largest = 0;
        foreach (var file in files)
        {
            if (file.Size is not long bytes)
                return null;
            total += bytes;
            largest = Math.Max(largest, bytes);
        }
        return total - largest;
    }

    private static string Number(decimal value) => HtmlEncoder.Default.Encode(value.ToString("N0", CultureInfo.InvariantCulture));
    private static string Size(decimal? bytes) => bytes is decimal value ? $"{Number(value)} bytes" : "Unknown";
}
