# photo-lib-organizer

[![CI](https://github.com/asizikov/photo-lib-organizer/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/asizikov/photo-lib-organizer/actions/workflows/ci.yml)

Weekend-ish project that I use to organize a dump of my photos. 

There are a few things that it does at the moment: 

* Scans a directory and builds an index (Filename, location, EXIF information, Hash), skipping unchanged files on reruns and removing entries for deleted files
* Finds potential duplicates by matching file hashes
* Updates file created dates to photo taken date when mismatch is detected

## Prerequisites

- The .NET 11 SDK (11.0.100 or a later 11.0 feature band, as pinned in `global.json`). It includes the .NET 11 runtime needed to run the app and tests.
- No database server is required. The optional dev container provides the .NET 11 SDK.

## Build and run

From the repository root, build the solution:

```sh
dotnet build
```

Run from the application directory. Point the organizer at a **copy** of your photos for a test run: it can modify file creation dates. Keep the index outside the directory being scanned. Settings load in this order, with later sources taking precedence: `appsettings.json`, `appsettings.{Environment}.json`, user secrets in `Development`, environment variables, then command-line arguments.

```sh
cd src/Organizer.Application
export ConnectionStrings__PhotolibOrganizerDb="Data Source=/path/to/test-index.db"
dotnet run -- --help
dotnet run -- index /path/to/test-photos --dry-run
dotnet run -- index /path/to/test-photos
dotnet run -- duplicates
dotnet run -- duplicates --html /path/to/duplicates.html
dotnet run -- fix-dates --dry-run
dotnet run -- fix-dates
```

`index [dirs...]` only updates the index. If you supply directories, they replace the configured list for that run. `fix-dates` uses the dates already stored in the index.

Indexing scans `.jpg`, `.jpeg`, `.heic`, and `.png` files (case-insensitive). It skips other extensions before reading file contents. Rerun `index` to remove previously indexed unsupported files from scanned directories; this removes only index entries, not the files.

Without a command, the organizer indexes the configured directories and then fixes dates. Use double underscores for environment variables and a zero-based index for each directory:

```sh
AppConfiguration__OrganizerConfiguration__DirectoriesToProcess__0=/path/to/test-photos dotnet run
```

`--dry-run` works before or after a command. Index previews report new, updated and pruned counts without creating or updating the database. Date previews report the number of proposed fixes; add `--show-files` to list paths and target dates. With no command, `--dry-run` previews date fixes against the would-be index, including newly discovered files. `duplicates` always leaves the index and photos unchanged; `--html` cannot be combined with `--dry-run` because it writes a report file.

Help exits successfully without opening the index. Invalid commands, invalid input, and processing failures return a nonzero exit code; recoverable per-file failures do not stop other files from being processed.

By default, the app creates `photolib-organizer.db` next to the application binary (typically `bin/Debug/net11.0` for `dotnet run`). Use a writable, persistent directory outside the build output if you want to keep the index when cleaning or redeploying the app. Override it via `ConnectionStrings__PhotolibOrganizerDb` or `--ConnectionStrings:PhotolibOrganizerDb`; relative override paths resolve from the working directory. Use a local file backed by a filesystem that supports SQLite WAL. The default busy timeout is 30 seconds and can be overridden with `Default Timeout` in the connection string. For a persistent local override, use user secrets:

```sh
dotnet user-secrets set "ConnectionStrings:PhotolibOrganizerDb" "Data Source=/path/to/photo-index.db"
dotnet user-secrets set "AppConfiguration:OrganizerConfiguration:DirectoriesToProcess:0" "/path/to/test-photos"
DOTNET_ENVIRONMENT=Development dotnet run
```

`AppConfiguration:OrganizerConfiguration:MaxDegreeOfParallelism` sets the maximum number of files processed concurrently in either phase. It defaults to `10` and must be positive. Compare the elapsed time and files/sec logged for each phase to tune it for your storage. Throughput counts all attempted files, including those skipped after an error.

Database writes in both phases go through a single writer in batches of `AppConfiguration:OrganizerConfiguration:WriteBatchSize` rows (default `500`, must be positive), each batch in its own transaction. If a batch fails, it is retried row by row so only the failing file is skipped. A cancelled run (Ctrl+C) never leaves a partially written batch: batches already committed are kept and the next run continues from there.

The CLI reports elapsed time and file counts for each completed phase and total elapsed time for the run. Progress is logged in increments of roughly `WriteBatchSize` processed files, including during dry runs.

Reruns are incremental. A file whose path, size and last-write time (UTC) match its index entry is skipped without reading EXIF or hashing; anything else is re-indexed. Entries created before last-write times were stored are re-indexed once. After a directory is fully scanned, entries for files that no longer exist under it are removed. A configured directory that is missing or unreadable is skipped with a warning and its entries are kept, as are entries under unreadable subdirectories and files that failed to index. Each run logs new, updated, unchanged, pruned and failed counts.

## Browse the photo index

The ASP.NET Core dashboard reads an existing SQLite index and does not migrate it or change any photos. Run `index` first, then from the repository root:

```sh
dotnet run --project src/Organizer.Web -- --urls http://localhost:5180 --ConnectionStrings:PhotolibOrganizerDb "Data Source=/absolute/path/to/photo-index.db"
```

Open <http://localhost:5180>. **Summary** shows the number of indexed files, duplicate groups, extra copies and geotagged files. **Duplicates** compares any copy to the first in its hash group, with indexed metadata and available previews.

**Map** fetches at most 96 clusters per visible area. Zoom in to see up to eight photo previews, then select a preview to open a dismissible gallery without leaving the map. The gallery shows 20 files per page with the date taken and saved location, and loads previews as you scroll within it. JPEG, PNG and WebP previews use the browser's image decoder. HEIC and HEIF previews use a WebAssembly decoder loaded from jsDelivr; photos are decoded locally and never sent to the CDN.

The dashboard is intended for local use with a trusted index and only accepts loopback requests. SQLite opens the database read-only, but WAL mode can use sidecar files. The map requires internet access for Leaflet and OpenStreetMap tiles; tile requests reveal the map area being viewed to OpenStreetMap, but do not include the indexed photos or metadata.

## Look up places offline

Download and extract the [full Natural Earth GeoPackage](https://naciscdn.org/naturalearth/packages/natural_earth_vector.gpkg.zip) (about 436 MB compressed). The standalone C# app reads it locally. The lookup and report modes are read-only. Run it from the repository root:

```powershell
dotnet run --file .\tools\map-location.cs -- "C:\data\natural_earth_vector.gpkg" 48.8566 2.3522
dotnet run --file .\tools\map-location.cs -- "C:\data\natural_earth_vector.gpkg" --photo-index "C:\data\photolib-organizer.db" > photo-locations.jsonl
dotnet run --file .\tools\map-location.cs -- "C:\data\natural_earth_vector.gpkg" --photo-index "C:\data\photolib-organizer.db" --apply "C:\data\before-location-backfill.db"
```

Batch mode emits one JSON line per distinct valid GPS pair, with the number of photos at that pair. Missing or ambiguous matches are `null`. Natural Earth uses simplified boundaries. `region` is its administrative subdivision (e.g. the department of Paris); `parentRegion` is the broader geographic grouping when provided (e.g. Ile-de-France). `nearbyCity` is the closest mapped town or city in the same country within 50 km, not a municipality boundary match. Close any process writing to the index before running. Check the exit code before using a redirected report, which contains private GPS coordinates.

`--apply` creates a backup at the specified new path before filling blank `PhotoFiles.Location` values for photos with a country match. It preserves existing labels, leaves unmatched rows alone, and updates only the index, never the photo files.

## Test

From the repository root, run `dotnet test`. The integration test uses synthetic photos and a temporary SQLite file with no external services.

## EF Core migrations

Mutating runs apply SQLite migrations and enable write-ahead logging (WAL). Previews and `duplicates` never migrate the index or create SQLite sidecars. If a pending WAL or rollback journal prevents a safe read, close other index users and let a writable SQLite connection recover or checkpoint the index before retrying. Run `index` first if `duplicates` or `fix-dates --dry-run` reports that the index is missing.

The original SQL Server migrations were replaced with one SQLite baseline. There is no data migration: remove any old connection-string overrides and rerun the organizer to rebuild the index from your photos.

File paths are unique and matched case-sensitively. SQLite keeps the model's string length metadata but does not enforce those lengths. The design-time factory uses the same SQLite defaults and configuration sources as the app. With `dotnet-ef` installed, check migration discovery and model parity:

```sh
cd src/Organizer.Application
dotnet ef migrations list --no-connect
dotnet ef migrations has-pending-model-changes
```

## Find duplicates

`duplicates` prints each matching hash, copy count, and the size and path of each copy. Add `--html <path>` to write a self-contained report instead. The destination directory must already exist. Rerunning the command at the same path replaces the previous duplicates report, not other files. The report includes full local photo paths, so review it before sharing.

The report counts all indexed files in duplicate groups and the extra copies beyond one per group. Reclaimable space is the sum of indexed sizes after keeping the largest copy in each group. Groups with missing sizes show unknown reclaimable space and are excluded from the total.

From the repository root, use the optional `sqlite3` CLI to list all paths in each matching hash group. `query_only` prevents data changes while allowing SQLite to manage its WAL sidecars:

```sh
db=/path/to/photo-index.db
test -f "$db" && sqlite3 -bail -header -column -cmd 'PRAGMA query_only = ON;' "$db" < dbscripts/find-duplicates.sql
```

## Architecture

- `src/Organizer.Application`: console host and workflow services, the `Domain` entity, and `Persistence` for EF Core.
- `src/Organizer.Web`: local, read-only ASP.NET Core dashboard backed by the same SQLite index.
- `tests/Organizer.Application.Tests`: tests for the console app, including DI scopes and migration discovery.
- `tests/Organizer.Web.Tests`: SQLite query tests for the dashboard, including a 45,000-file map fixture.

```mermaid
flowchart TD
    Start([Application Start]) --> CLI[Parse CLI command]
    CLI -->|mutating| INIT[Apply SQLite migrations and enable WAL]
    INIT --> WF[Run selected operation]
    CLI -->|read-only| RO[Open existing index without writes]
    RO --> WF

    WF -->|index / default| BI[IndexBuilder]
    WF -->|duplicates| DUP[DuplicateFinder]
    DUP --> DB
    
    subgraph indexing ["Phase 1: Build Index"]
        BI --> LOAD[Load existing index once
path, size, last-write time]
        LOAD --> ENUM[Recursively enumerate files]
        ENUM -->|lazy file paths| INDEXLOOP[Parallel.ForEachAsync]
        INDEXLOOP -->|bounded concurrency| EXT[PhotoFileIndexer]
        
        subgraph extraction ["Per-file DI scope"]
            EXT --> SKIP{Path, size and\nlast-write time\nmatch index?}
            SKIP -->|yes| UNCHANGED[Skip: unchanged]
            SKIP -->|no| FDE[FileDataExtractorService]
            
            FDE --> EXIF[Read EXIF metadata\nDate, GPS coords]
            FDE --> FNP[FileNameParser\nFallback date extraction]
            FDE --> HASH[Calculate MD5 hash]
            
            EXIF --> PF[PhotoFile entity]
            FNP --> PF
            HASH --> PF
        end
        
        PF -->|bounded channel| WRITER[Single writer
WriteBatchSize rows per transaction]
        WRITER --> STORE[PhotoFileStore]
        STORE --> CTX[ApplicationDbContext]
        CTX --> DB[(SQLite\nPhotoFiles)]
        INDEXLOOP -->|after a full scan| PRUNE[Prune entries for\ndeleted files]
        PRUNE --> DB
    end

    WF -->|fix-dates / default after indexing| UFD[FileCreatedDateUpdater]
    
    subgraph datefix ["Phase 2: Fix File Dates"]
        UFD --> QUERY[Query files where\nPhotoTaken ≠ FileCreated]
        DB --> QUERY
        QUERY -->|streamed rows| DATELOOP[Parallel.ForEachAsync]
        DATELOOP -->|bounded concurrency| SETDATE[Set file creation time\nto PhotoTaken date]
        SETDATE -->|bounded channel| DATEWRITER[Single writer
batched FileCreated updates]
        DATEWRITER --> DB
    end

    style indexing fill:#e8f4f8,stroke:#2196F3
    style extraction fill:#fff3e0,stroke:#FF9800
    style datefix fill:#e8f5e9,stroke:#4CAF50
```

## Tech stack

* .NET 11
* SQLite

## Plans

* Remove duplicates ✨
* Sort and group files by
  * Year-month taken 📆
  * Location 🌍


This project is built with 💖 and <img src="https://www.podfeet.com/blog/wp-content/uploads/2021/09/GitHub-Copilot-logo-1040x650.png" width="45" /> Copilot.
