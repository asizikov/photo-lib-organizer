# photo-lib-organizer

Weekend-ish project that I use to organize a dump of my photos. 

There are a few things that it does at the moment: 

* Scans a directory and builds an index (Filename, location, EXIF information, Hash)
* Detects duplicates based on hash value and build an html page for me to review
* Updates file created dates to photo taken date when mismatch is detected

## Prerequisites

- A .NET SDK that can build `net10.0` (.NET 10 or later). Running the app or tests normally requires the .NET 10 runtime (`Microsoft.NETCore.App` 10.0.x), which is included in the .NET 10 SDK. A newer SDK can build the solution but does not provide the .NET 10 runtime.
- SQL Server for running the organizer. The dev container includes SQL Server 2022.

## Build and run

From the repository root, build the solution:

```sh
dotnet build
```

Run from the application directory. The default photo path is a blank placeholder; override it with a test photo directory on the first run because the organizer can modify file creation dates. Settings load in this order, with later sources taking precedence: `appsettings.json`, `appsettings.{Environment}.json`, user secrets in `Development`, environment variables, then command-line arguments.

```sh
cd src/Organizer.Application
dotnet run -- --AppConfiguration:OrganizerConfiguration:DirectoriesToProcess:0 /path/to/test-photos
```

Use double underscores for environment variables and a zero-based index for each directory:

```sh
AppConfiguration__OrganizerConfiguration__DirectoriesToProcess__0=/path/to/test-photos dotnet run
```

Override the default SQL Server connection via `ConnectionStrings__PhotolibOrganizerDb` or `--ConnectionStrings:PhotolibOrganizerDb`. For a persistent local override, put the connection string in user secrets rather than in tracked files:

```sh
dotnet user-secrets set "ConnectionStrings:PhotolibOrganizerDb" "<your SQL Server connection string>"
dotnet user-secrets set "AppConfiguration:OrganizerConfiguration:DirectoriesToProcess:0" "/path/to/test-photos"
DOTNET_ENVIRONMENT=Development dotnet run
```

`AppConfiguration:OrganizerConfiguration:MaxDegreeOfParallelism` sets the maximum number of files processed concurrently in either phase. It defaults to `10` and must be positive. Compare the elapsed time and files/sec logged for each phase to tune it for your storage. Throughput counts all attempted files, including those skipped after an error.

## Test

From the repository root, run `dotnet test`. If you only have a newer runtime installed, opt in to major runtime roll-forward for that invocation:

```sh
DOTNET_ROLL_FORWARD=Major dotnet test
```

Use the same prefix with `dotnet run` for the console app if needed.

## EF Core migrations

The app project contains the SQL Server context, design-time factory, and existing migrations. The factory reads the same configuration sources from the working directory and falls back to local SQL Express if no connection string is configured. To forward command-line settings to it, append them after `--` in a `dotnet ef` command. With `dotnet-ef` installed, check migration discovery and model parity from the repository root without connecting to SQL Server:

```sh
cd src/Organizer.Application
dotnet ef migrations list --no-connect
dotnet ef migrations has-pending-model-changes
```

## Architecture

- `src/Organizer.Application`: console host and workflow services, the `Domain` entity, and `Persistence` for EF Core.
- `tests/Organizer.Application.Tests`: tests for the console app, including DI scopes and migration discovery.

```mermaid
flowchart TD
    Start([Application Start]) --> WF[WorkflowService\nBackgroundService]

    WF -->|for each configured directory| BI[IndexBuilder]
    
    subgraph indexing ["Phase 1: Build Index"]
        BI --> ENUM[Recursively enumerate files]
        ENUM -->|lazy file paths| INDEXLOOP[Parallel.ForEachAsync]
        INDEXLOOP -->|bounded concurrency| EXT[PhotoFileIndexer]
        
        subgraph extraction ["Per-file DI scope"]
            EXT --> FDE[FileDataExtractorService]
            
            FDE --> EXIF[Read EXIF metadata\nDate, GPS coords]
            FDE --> FNP[FileNameParser\nFallback date extraction]
            FDE --> HASH[Calculate MD5 hash]
            
            EXIF --> PF[PhotoFile entity]
            FNP --> PF
            HASH --> PF
            PF --> STORE[PhotoFileStore]
        end
        
        STORE --> CTX[ApplicationDbContext]
        CTX --> DB[(MS SQL\nPhotoFiles)]
    end

    WF -->|after indexing| UFD[FileCreatedDateUpdater]
    
    subgraph datefix ["Phase 2: Fix File Dates"]
        UFD --> QUERY[Query files where\nPhotoTaken ≠ FileCreated]
        DB --> QUERY
        QUERY -->|streamed rows| DATELOOP[Parallel.ForEachAsync]
        DATELOOP -->|bounded concurrency| SETDATE[Set file creation time\nto PhotoTaken date]
        SETDATE -->|persist FileCreated| DB
    end

    style indexing fill:#e8f4f8,stroke:#2196F3
    style extraction fill:#fff3e0,stroke:#FF9800
    style datefix fill:#e8f5e9,stroke:#4CAF50
```

## Tech stack

* .NET 10
* MS SQL

## Plans

* Remove duplicates ✨
* Sort and group files by
  * Year-month taken 📆
  * Location 🌍


This project is built with 💖 and <img src="https://www.podfeet.com/blog/wp-content/uploads/2021/09/GitHub-Copilot-logo-1040x650.png" width="45" /> Copilot.
