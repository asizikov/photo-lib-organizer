using System.CommandLine;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;
using Organizer.Application.DependencyInjection;
using Organizer.Application.Persistence;
using Organizer.Application.Services;
using Organizer.Domain.Entities;

namespace Organizer.Application;

internal static class OrganizerCli
{
    private enum Operation { All, Index, FixDates, Duplicates }

    public static Task<int> RunAsync(string[] args)
    {
        var dryRun = new Option<bool>("--dry-run") { Recursive = true, Description = "Preview without making changes." };
        var showFiles = new Option<bool>("--show-files") { Recursive = true, Description = "List individual proposed date changes during a dry run." };
        var directories = new Argument<string[]>("dirs")
        {
            Arity = ArgumentArity.ZeroOrMore,
            Description = "Photo directories, overriding configured directories."
        };
        var root = new RootCommand("Index photos and fix their creation dates. Without a command, run both operations.");
        var index = new Command("index", "Update the photo index incrementally.");
        var dates = new Command("fix-dates", "Set creation dates to the indexed photo dates.");
        var duplicates = new Command("duplicates", "List photos with matching content hashes.");
        var html = new Option<string?>("--html")
        {
            Arity = ArgumentArity.ExactlyOne,
            HelpName = "path",
            Description = "Write or replace a self-contained HTML report."
        };
        index.Arguments.Add(directories);
        duplicates.Options.Add(html);
        root.Options.Add(dryRun);
        root.Options.Add(showFiles);
        root.Subcommands.Add(index);
        root.Subcommands.Add(dates);
        root.Subcommands.Add(duplicates);

        var (commandArgs, configurationArgs) = SplitArguments(args);
        root.SetAction((result, token) => RunTimedAsync(Operation.All, result.GetValue(dryRun), result.GetValue(showFiles), [], configurationArgs, token));
        index.SetAction((result, token) => RunTimedAsync(Operation.Index, result.GetValue(dryRun), false,
            result.GetValue(directories) ?? [], configurationArgs, token));
        dates.SetAction((result, token) => RunTimedAsync(Operation.FixDates, result.GetValue(dryRun), result.GetValue(showFiles), [], configurationArgs, token));
        duplicates.SetAction((result, token) => RunTimedAsync(Operation.Duplicates, result.GetValue(dryRun), false, [],
            configurationArgs, token, result.GetValue(html)));
        return root.Parse(commandArgs).InvokeAsync();
    }

    private static async Task<int> RunTimedAsync(Operation operation, bool dryRun, bool showFiles, string[] directories,
        string[] configurationArgs, CancellationToken cancellationToken, string? htmlPath = null)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            return await ExecuteAsync(operation, dryRun, showFiles, directories, configurationArgs, cancellationToken, htmlPath);
        }
        finally
        {
            Console.WriteLine($"Total elapsed: {stopwatch.Elapsed.TotalSeconds:F3} s");
        }
    }

    private static (string[] Command, string[] Configuration) SplitArguments(string[] args)
    {
        var command = new List<string>();
        var configuration = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                command.AddRange(args[i..]);
                break;
            }

            var key = arg.Split('=', 2)[0];
            if (key.StartsWith("--AppConfiguration:", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("--ConnectionStrings:", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("--Logging:", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("--environment", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("--contentRoot", StringComparison.OrdinalIgnoreCase))
            {
                if (key != arg)
                {
                    configuration.Add(arg);
                    continue;
                }

                if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                {
                    configuration.Add($"{key}={args[++i]}");
                    continue;
                }
            }

            command.Add(arg);
        }

        return (command.ToArray(), configuration.ToArray());
    }

    private static async Task<int> ExecuteAsync(Operation operation, bool dryRun, bool showFiles, string[] directories,
        string[] configurationArgs, CancellationToken cancellationToken, string? htmlPath)
    {
        if (dryRun && htmlPath is not null)
            throw new ArgumentException("--html cannot be combined with --dry-run.");

        var builder = Host.CreateApplicationBuilder(configurationArgs);
        var connectionString = SqliteDatabase.GetConnectionString(builder.Configuration);
        var readOnly = dryRun || operation == Operation.Duplicates ? new ReadOnlyIndex(connectionString) : null;
        if (readOnly is { Exists: false } && operation is Operation.FixDates or Operation.Duplicates)
            throw new InvalidOperationException("No SQLite index exists. Run index first.");
        if (directories.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Directory arguments cannot be blank.");

        builder.Services.AddApplication(builder.Configuration, readOnly?.ConnectionString ?? connectionString, directories);
        using var host = builder.Build();
        var services = host.Services;
        var options = services.GetRequiredService<IOptions<OrganizerOptions>>().Value;
        if (operation == Operation.Index && options.DirectoriesToProcess.Length == 0)
            throw new ArgumentException("Specify a photo directory or configure DirectoriesToProcess.");
        if (readOnly is null)
            await services.GetRequiredService<SqliteDatabase>().InitializeAsync(cancellationToken);

        var failed = false;
        Dictionary<string, PhotoFile?>? changes = dryRun && operation == Operation.All ? new(StringComparer.Ordinal) : null;
        if (operation is Operation.All or Operation.Index)
            failed = await RunIndexAsync(services, options.DirectoriesToProcess, dryRun, readOnly?.Exists ?? true, changes, cancellationToken);
        if (operation is Operation.All or Operation.FixDates)
        {
            var updater = services.GetRequiredService<IFileCreatedDateUpdater>();
            if (dryRun)
                await updater.PreviewAsync(readOnly!.Exists, changes, Console.Out, showFiles, cancellationToken);
            else
                failed |= await updater.UpdateFileCreatedDatesAsync(cancellationToken) != 0;
        }

        if (operation == Operation.Duplicates)
        {
            if (htmlPath is not null)
            {
                var outputPath = await WriteDuplicatesAsync(services, readOnly!, htmlPath, options.WriteBatchSize,
                    cancellationToken);
                Console.WriteLine($"Wrote duplicates report to {outputPath}");
                return 0;
            }
            await ListDuplicatesAsync(services, options.WriteBatchSize, cancellationToken);
        }

        readOnly?.VerifyUnchanged();
        return failed ? 1 : 0;
    }

    private static async Task<bool> RunIndexAsync(IServiceProvider services, string[] directories, bool dryRun,
        bool databaseExists, Dictionary<string, PhotoFile?>? changes, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var indexer = services.GetRequiredService<IIndexBuilder>();
        var roots = directories.Select(Path.TrimEndingDirectorySeparator).ToArray();
        var result = dryRun
            ? await indexer.PreviewAsync(roots, databaseExists, changes, cancellationToken)
            : await indexer.BuildIndexAsync(roots, cancellationToken);
        var elapsed = stopwatch.Elapsed.TotalSeconds;
        if (dryRun)
        {
            Console.WriteLine($"Index preview: {result.New} new, {result.Updated} updated, {result.Unchanged} unchanged (skipped), {result.Pruned} pruned, {result.Failed} failed; {result.Processed} files in {elapsed:F3} s");
        }
        else
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(OrganizerCli)).LogInformation(
                "Indexing: {New} new, {Updated} updated, {Unchanged} unchanged (skipped), {Pruned} pruned, {Failed} failed; {Processed} files in {ElapsedSeconds:F3} s ({FilesPerSecond:F2} files/sec)",
                result.New, result.Updated, result.Unchanged, result.Pruned, result.Failed, result.Processed, elapsed,
                elapsed > 0 ? result.Processed / elapsed : 0);
        }
        return result.UnreadableDirectories != 0 || result.Failed != 0;
    }

    private static async Task ListDuplicatesAsync(IServiceProvider services, int batchSize, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(OrganizerCli));
        var progress = new FileProcessingProgress(logger, "Duplicate search", batchSize);
        await using var scope = services.CreateAsyncScope();
        var finder = scope.ServiceProvider.GetRequiredService<DuplicateFinder>();
        string? previousHash = null;
        await foreach (var file in finder.FindAsync().WithCancellation(cancellationToken))
        {
            if (file.Hash != previousHash)
            {
                Console.WriteLine($"{file.Hash} ({file.CopyCount} copies)");
                previousHash = file.Hash;
            }

            var size = file.Size is long bytes ? $"{bytes} bytes" : "unknown size";
            Console.WriteLine($"  {size}: {file.Path}");
            progress.Advance();
        }

        if (previousHash is null)
            Console.WriteLine("No duplicates found.");
        Console.WriteLine($"Duplicate search: {progress.Processed} matching files in {stopwatch.Elapsed.TotalSeconds:F3} s");
    }

    private static async Task<string> WriteDuplicatesAsync(IServiceProvider services, ReadOnlyIndex index,
        string htmlPath, int batchSize, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var outputPath = Path.GetFullPath(htmlPath);
        var fileName = Path.GetFileName(outputPath).TrimEnd(' ', '.');
        if (fileName.Length == 0)
            throw new ArgumentException("Specify an HTML report file path.");
        if (index.IsDatabasePath(outputPath))
            throw new ArgumentException("The HTML report cannot replace the SQLite index.");
        if (fileName.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("-shm", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("-journal", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The HTML report cannot use a SQLite sidecar filename.");
        }
        if (Directory.Exists(outputPath))
            throw new IOException($"The HTML report destination is a directory: {outputPath}");

        var files = new List<DuplicateFile>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(OrganizerCli));
        var progress = new FileProcessingProgress(logger, "Duplicate search", batchSize);
        await using (var scope = services.CreateAsyncScope())
        {
            var finder = scope.ServiceProvider.GetRequiredService<DuplicateFinder>();
            await foreach (var file in finder.FindAsync().WithCancellation(cancellationToken))
            {
                files.Add(file);
                progress.Advance();
            }
        }

        var directory = Path.GetDirectoryName(outputPath) ?? throw new ArgumentException("Specify an HTML report file path.");
        var stagedPath = Path.Combine(directory, $".duplicates-{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        var published = false;
        try
        {
            await using (stream)
            {
                await using var writer = new StreamWriter(stream, leaveOpen: true);
                await DuplicateHtmlReport.WriteAsync(writer, files, cancellationToken);
            }
            var replaceExisting = File.Exists(outputPath);
            if (replaceExisting && !await DuplicateHtmlReport.IsReportAsync(outputPath, cancellationToken))
                throw new IOException($"The HTML report destination is not an existing duplicates report: {outputPath}");

            index.VerifyUnchanged();
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagedPath, outputPath, overwrite: replaceExisting);
            published = true;
        }
        finally
        {
            if (!published)
                File.Delete(stagedPath);
        }

        Console.WriteLine($"Duplicate report: {files.Count} matching files in {stopwatch.Elapsed.TotalSeconds:F3} s");
        return outputPath;
    }
}
