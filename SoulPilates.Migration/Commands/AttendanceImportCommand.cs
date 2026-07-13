using System.Globalization;
using CsvHelper;
using CsvHelper.Configuration;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Csv;
using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Imports the studio's <c>Classes</c> sheet into the <see cref="Attendance"/>
/// collection. Last importer of Phase 1.
///
/// Per SOW \u00a74.3 / \u00a719.4 (and the slice spec at line 362 of the plan):
///   <b>No <see cref="CalendarSession"/> records are created.</b> Every imported
///   attendance has <c>CalendarSessionId = null</c>, marking it as a migrated
///   historical row. Future analytics that joins on sessions will treat these
///   as "expected null" and skip.
///
/// <b>No package deduction is applied.</b> Balances are already correct as
/// reflected in the P1-S09 import (the receptionist had been keeping
/// <c>classes_used</c> in sync manually); replaying every attendance through the
/// wallet would double-deduct.
///
/// Reserved ghost client IDs <c>9998</c>/<c>9999</c> represent free-class
/// rollups in the legacy sheet; their per-row attendances are skipped here
/// (the IsFreeClass *flag* on a real-client attendance is what we store going
/// forward, not a ghost-client row).
///
/// Idempotency: <c>ExternalKey = "attendance:sheet:{receipt_id}:{class_id}:{client_sheet_id}"</c>.
/// </summary>
internal sealed class AttendanceImportCommand : IMigrationCommand
{
    private const string CollectionName = "Attendances";
    private const string ExternalKeyPrefix = "attendance:sheet:";

    private const string ClientCollectionName = "Clients";
    private const string ClientExternalKeyPrefix = "client:sheet-row:";

    private const string PackageCollectionName = "ClientPackages";
    private const string PackageExternalKeyPrefix = "package:sheet:";

    /// <summary>Reserved free-class rollup IDs in the legacy sheet (\u00a719.4).</summary>
    private static readonly HashSet<string> ReservedGhostClientIds = new(StringComparer.Ordinal)
    {
        "9998",
        "9999",
    };

    /// <summary>The notes string stamped on every migrated attendance.</summary>
    private const string MigrationNote = "Migrated \u2014 pre-cutover historical record";

    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IMongoCollection<Client> _clients;
    private readonly IMigrationImportTracker _tracker;

    public AttendanceImportCommand(MongoDbContext db, IMigrationImportTracker tracker)
    {
        _attendances = db.GetCollection<Attendance>(CollectionName);
        _clients = db.GetCollection<Client>(ClientCollectionName);
        _tracker = tracker;
    }

    public string Name => "attendances";

    public string Description => "Import the sheet's Classes tab.";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        if (string.IsNullOrWhiteSpace(csvPath))
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error, "Missing required --csv <path>.");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }
        if (!File.Exists(csvPath))
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error, $"CSV file not found: {csvPath}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        var csvConfig = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            PrepareHeaderForMatch = args => (args.Header ?? string.Empty).Trim().ToLowerInvariant(),
            MissingFieldFound = null,
            BadDataFound = null,
        };

        List<AttendanceCsvRow> rows;
        try
        {
            using var reader = new StreamReader(csvPath);
            using var csv = new CsvReader(reader, csvConfig);
            rows = csv.GetRecords<AttendanceCsvRow>().ToList();
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Failed to parse CSV ({ex.GetType().Name}): {ex.Message}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        var seenInBatch = new HashSet<string>(StringComparer.Ordinal);

        // Pre-load all imported clients into memory once (for the denormalized
        // ClientName / ClientPhone / ClientEmail copy onto each attendance).
        // 294 clients * ~200 bytes \u2248 60 KB \u2014 negligible.
        var allClients = await _clients.Find(_ => true).ToListAsync(ct);
        var clientById = allClients.ToDictionary(c => c.Id!, c => c);

        for (int i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];
            var rowNum = i + 1;

            var receiptId = (row.receipt_id ?? string.Empty).Trim();
            var classId = (row.class_id ?? string.Empty).Trim();
            var clientSheetId = (row.client_sheet_id ?? string.Empty).Trim();

            // 1) Required fields for idempotency key.
            if (receiptId.Length == 0 || classId.Length == 0)
            {
                report.AddIssue(rowNum, "receipt_id/class_id", MigrationIssueSeverity.Error,
                    "Missing receipt_id or class_id; row rejected (cannot form idempotency key).");
                continue;
            }
            if (clientSheetId.Length == 0)
            {
                report.AddIssue(rowNum, "client_sheet_id", MigrationIssueSeverity.Error,
                    "Missing client_sheet_id; row rejected.");
                continue;
            }

            // 2) Reserved ghost client \u2192 skip with Info per the slice spec.
            if (ReservedGhostClientIds.Contains(clientSheetId))
            {
                report.AddIssue(rowNum, "client_sheet_id", MigrationIssueSeverity.Info,
                    $"Reserved ghost client ID {clientSheetId} (sheet's free-class rollup); skipped.");
                report.Skipped++;
                continue;
            }

            // 3) Idempotency
            var key = ExternalKeyPrefix + receiptId + ":" + classId + ":" + clientSheetId;
            if (!seenInBatch.Add(key))
            {
                report.AddIssue(rowNum, null, MigrationIssueSeverity.Info,
                    $"Duplicate of an earlier row in this batch ({key}); skipped.");
                report.Skipped++;
                continue;
            }
            var alreadyImported = await _tracker.FindAsync(CollectionName, key, ct);
            if (alreadyImported != null)
            {
                report.AddIssue(rowNum, null, MigrationIssueSeverity.Info,
                    $"Already imported on {alreadyImported.ImportedAt:yyyy-MM-dd HH:mm}Z; skipped.");
                report.Skipped++;
                continue;
            }

            // 4) Client lookup via migration log \u2192 entity.
            var clientKey = ClientExternalKeyPrefix + clientSheetId;
            var clientLog = await _tracker.FindAsync(ClientCollectionName, clientKey, ct);
            if (clientLog == null)
            {
                report.AddIssue(rowNum, "client_sheet_id", MigrationIssueSeverity.Error,
                    $"No imported Client found for client_sheet_id={clientSheetId}. Did you run `clients` first?");
                continue;
            }
            if (!clientById.TryGetValue(clientLog.EntityId, out var client))
            {
                // The migration log says this client was imported, but it's no
                // longer in the Clients collection. That's a corrupted-state error;
                // surface it loudly rather than silently dropping the row.
                report.AddIssue(rowNum, "client_sheet_id", MigrationIssueSeverity.Error,
                    $"Client {clientLog.EntityId} referenced by migration log but missing from collection; row rejected.");
                continue;
            }

            // 5) Optional package lookup. The combination receipt_id + package_id
            //    is the same key used in P1-S09. A miss is just a Warning, not
            //    an Error \u2014 freelance-style attendances never had a package row.
            string? packageInstanceId = null;
            var packageSheetId = (row.package_sheet_id ?? string.Empty).Trim();
            if (packageSheetId.Length > 0)
            {
                var pkgKey = PackageExternalKeyPrefix + receiptId + ":" + packageSheetId;
                var packageLog = await _tracker.FindAsync(PackageCollectionName, pkgKey, ct);
                if (packageLog != null)
                {
                    packageInstanceId = packageLog.EntityId;
                }
                else
                {
                    report.AddIssue(rowNum, "package_sheet_id", MigrationIssueSeverity.Warning,
                        $"No imported Package for receipt={receiptId} package={packageSheetId}; attendance will have no PackageInstanceId.");
                }
            }

            // 6) Field parsing.
            var classDate = ParseFlexibleDate(row.class_date) ?? DateTime.UtcNow;
            var format = MapFormat(row.format);
            var isFreeClass = IsYes(row.is_free_class);

            // count_as_class blank \u2192 treat as Y (sensible default for sheet rows).
            var countsTowardsCommission = string.IsNullOrWhiteSpace(row.count_as_class)
                ? true
                : IsYes(row.count_as_class);

            var attendance = new Attendance
            {
                CalendarSessionId = null, // P1-S10 contract: no synthetic sessions
                ClientId = clientLog.EntityId,
                PackageInstanceId = packageInstanceId,
                Status = "CHECKED_IN", // historical rows are completed
                IsFreeClass = isFreeClass,
                CountsTowardsCommission = countsTowardsCommission,
                BookedAt = classDate,
                BookingReference = $"MIG-{receiptId}-{classId}",
                ClientName = client.FullName,
                ClientPhone = client.PhoneNumber,
                ClientEmail = client.Email,
                BookingSource = "ADMIN",
                EquipmentType = format == "PRIVATE" ? "Reformer" : null,
                Goals = null,
                PaymentMethod = packageInstanceId != null ? "PACKAGE_CREDIT" : "PAY_AT_STUDIO",
            };

            if (!commit)
            {
                report.Created++;
                continue;
            }

            await _attendances.InsertOneAsync(attendance, cancellationToken: ct);
            var pkgDisplay = packageInstanceId ?? "<none>";
            await _tracker.RecordAsync(
                CollectionName,
                key,
                attendance.Id!,
                notes: $"Imported att for client {clientSheetId} on {classDate:yyyy-MM-dd}; pkg={pkgDisplay}",
                ct);

            report.Created++;
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    // -----------------------------------------------------------------
    // Mapping helpers
    // -----------------------------------------------------------------

    private static string MapFormat(string? raw)
    {
        var key = (raw ?? string.Empty).Trim().ToUpperInvariant();
        return key switch
        {
            "GROUP" => "GROUP",
            "PRIVATE" => "PRIVATE",
            _ => "GROUP",
        };
    }

    private static bool IsYes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var v = raw.Trim().ToUpperInvariant();
        return v is "Y" or "YES" or "TRUE" or "1";
    }

    private static DateTime? ParseFlexibleDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string[] formats =
        {
            "yyyy-MM-dd",
            "M/d/yyyy",
            "MM/dd/yyyy",
            "d/M/yyyy",
            "dd/MM/yyyy",
            "yyyy/MM/dd",
        };
        if (DateTime.TryParseExact(raw.Trim(), formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
        {
            return dt;
        }
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
        {
            return dt;
        }
        return null;
    }
}
