# SoulPilates.Migration — Agent Notes

> Read this before adding or modifying an importer.

## What this project is

A small, dependency-light **console** harness for one-off data migration jobs.
Concretely: one-shot CLI invocations that read a CSV from the filesystem and
either write to MongoDB (`--commit`) or report what they would have written (`--dry-run`, default).

It is **not** a hosted service. It is **not** registered in the API container. The API does not know it exists.

## Layering

```
SoulPilates.Migration (this project)
    ├── references → SoulPilates.Core           (entities, interfaces)
    ├── references → SoulPilates.Infrastructure (MongoDbContext)
    └── references → SoulPilates.Services       (only if importers need domain services; today, none do)
```

The Migration host instantiates `MongoDbContext` directly via `Options.Create(...)`,
mirroring what `Program.cs` does in the API but without DI overhead.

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
`(CollectionName, ExternalKey)` pair is unique per import; importers query for it before
inserting into the primary collection.

> [!IMPORTANT]
> Do NOT add an `ExternalKey` field to `BaseEntity`. Migration concerns must not leak
> into the domain model. The sidecar collection exists precisely to keep them apart.

## Running

```powershell
# Default dry-run, prints what it would do, no writes.
dotnet run --project SoulPilates.Migration -- clients --csv .\data\clients.csv

# Persist to MongoDB.
dotnet run --project SoulPilates.Migration -- clients --csv .\data\clients.csv --commit

# Smoke check.
dotnet run --project SoulPilates.Migration -- ping
```

## Configuration

The host loads `appsettings.json` (and optionally `appsettings.Development.json`) from the
sibling `SoulPilates.API/` directory by walking up the binary path. Environment variables
override (e.g. `MongoDbSettings__ConnectionString=...`).

This guarantees the migration hits the *exact same* Mongo as a locally-running API.
