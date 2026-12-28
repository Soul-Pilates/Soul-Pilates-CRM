# SoulPilates.Migration — Agent Notes

> Read this before adding or modifying an importer.

## What this project is

The CLI imports historical records and runs maintenance commands. Dry-run is the default. The API never starts this tool.

## Layering

Program creates the database connection through MongoDbContext. BuildCommandTable calls CreateImport on each participating module. These factories return narrowly scoped contracts without registering live workers. Keep MongoDB queries and updates in the owning module. Never inject MongoDbContext, IMongoDatabase or IMongoCollection into a command.

Tracking owns MigrationImportLog, including lookups by external key, collection and prefix. Only WipeCommand gets IMigrationMaintenance. Keep the commit check before any drop. Staff handles the legacy InstructorContracts collection and retains it while unmatched records remain.

## Adding a new importer

1. Create `Commands/MyImportCommand.cs` implementing `IMigrationCommand`.
2. Register it in `Program.BuildCommandTable(...)`.
3. Add a row to the `PrintUsage()` help block.
4. Add a CSV row DTO under `Csv/MyImportCsvRow.cs` (don't reuse domain entities for parsing).
5. Use `IMigrationImportTracker` to record/read idempotency keys.
   Convention: `ExternalKey = "<domain>:<source>:<natural-id>"`, lowercase, e.g.
   `"client:sheet-row:0042"`.
6. Always:
   - Read **header-driven**, case-insensitive column names.
   - Produce `MigrationIssue` instead of throwing on per-row problems.
   - Honour `--dry-run` (the default): **no writes**, including no `MigrationImportLog` writes.
   - Idempotent on `--commit`: re-running reports `Skipped (already imported)`.

## Idempotency contract

`MigrationImportLog` is the source of truth for "have I imported this row before?". The
`(CollectionName, ExternalKey)` pair identifies a completed import. Check it before writing.
Run imports sequentially. Entity writes and tracker writes are separate operations, so inspect both after interrupted commits.

> [!IMPORTANT]
> Do NOT add an `ExternalKey` field to `BaseEntity`. Migration concerns must not leak
> into the domain model. The sidecar collection exists precisely to keep them apart.

## Running

```powershell
# Default dry-run, prints what it would do, no writes.
dotnet run --project Tools/SoulPilates.Migration -- clients --csv .\data\clients.csv

# Persist to MongoDB.
dotnet run --project Tools/SoulPilates.Migration -- clients --csv .\data\clients.csv --commit

# Smoke check.
dotnet run --project Tools/SoulPilates.Migration -- ping
```

## Configuration

The host loads `appsettings.json` (and optionally `appsettings.Development.json`) from the
sibling `SoulPilates.API/` directory by walking up the binary path. Environment variables
override (e.g. `MongoDbSettings__ConnectionString=...`).

Check the resolved database with `ping` before committing. Use an isolated database for tests.
