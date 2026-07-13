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
/// Imports the studio's <c>Clients</c> sheet (one CSV export per run) into the
/// <see cref="Client"/> collection. Idempotent on re-run: the
/// <see cref="IMigrationImportTracker"/> sidecar is consulted by
/// <c>ExternalKey = "client:sheet-row:{client_id}"</c>; matched rows are
/// reported as <c>Skipped</c> with no Mongo writes.
/// </summary>
internal sealed class ClientImportCommand : IMigrationCommand
{
    private const string CollectionName = "Clients";
    private const string ExternalKeyPrefix = "client:sheet-row:";

    /// <summary>Reserved sheet IDs that map to ghost clients (Free Group / Free Private).
    /// Skipped per SOW §2.4 — replaced by <c>Attendance.IsFreeClass</c> in the new model.</summary>
    private static readonly HashSet<string> ReservedGhostIds = new(StringComparer.Ordinal)
    {
        "9998",
        "9999",
    };

    /// <summary>
    /// Mapping from the sheet's free-form contact-platform labels to the
    /// entity's uppercase enum strings. Anything not in here is mapped to
    /// <c>NONE</c> with a warning issue.
    /// </summary>
    private static readonly Dictionary<string, string> ContactPlatformMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["whatsapp"] = "WHATSAPP",
        ["wa"] = "WHATSAPP",
        ["zalo"] = "ZALO",
        ["instagram"] = "INSTAGRAM",
        ["ig"] = "INSTAGRAM",
        ["facebook"] = "FACEBOOK",
        ["fb"] = "FACEBOOK",
        ["sms"] = "SMS",
        ["text"] = "SMS",
        ["email"] = "EMAIL",
        ["e-mail"] = "EMAIL",
        ["mail"] = "EMAIL",
        ["none"] = "NONE",
        [""] = "NONE",
    };

    private readonly IMongoCollection<Client> _clients;
    private readonly IMigrationImportTracker _tracker;

    public ClientImportCommand(MongoDbContext db, IMigrationImportTracker tracker)
    {
        _clients = db.GetCollection<Client>(CollectionName);
        _tracker = tracker;
    }

    public string Name => "clients";

    public string Description => "Import the sheet's Clients tab.";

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

        // ---------------------------------------------------------------
        // Parse phase — every row becomes a ClientCsvRow regardless of
        // validity. Validation/normalisation runs in the next phase so a
        // single malformed cell can't sink the whole batch.
        // ---------------------------------------------------------------
        var csvConfig = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            // Studio sheet exports occasionally have a leading BOM; CsvHelper
            // tolerates it but we explicitly normalise headers below.
            PrepareHeaderForMatch = args => (args.Header ?? string.Empty).Trim().ToLowerInvariant(),
            // Be lenient about ragged rows — sheets often have trailing empties.
            MissingFieldFound = null,
            BadDataFound = null,
        };

        List<ClientCsvRow> rows;
        try
        {
            using var reader = new StreamReader(csvPath);
            using var csv = new CsvReader(reader, csvConfig);
            rows = csv.GetRecords<ClientCsvRow>().ToList();
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Failed to parse CSV ({ex.GetType().Name}): {ex.Message}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        // ---------------------------------------------------------------
        // Per-row processing.
        // ---------------------------------------------------------------
        // 1-based row number (humans count from 1; row 1 in their head is
        // the first data row, not the header).
        for (int i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];
            var rowNum = i + 1;

            // 1) Reserved ghost clients are intentionally skipped.
            var sheetId = (row.client_id ?? string.Empty).Trim();
            if (ReservedGhostIds.Contains(sheetId))
            {
                report.AddIssue(rowNum, "client_id", MigrationIssueSeverity.Info,
                    $"Reserved ghost client ID {sheetId} \u2014 replaced by Attendance.IsFreeClass.");
                report.Skipped++;
                continue;
            }

            // 2) Required-field validation. Missing name = hard error; missing
            //    sheet ID is also a hard error (we can't form an idempotency key without it).
            if (string.IsNullOrWhiteSpace(sheetId))
            {
                report.AddIssue(rowNum, "client_id", MigrationIssueSeverity.Error,
                    "Missing client_id; cannot form idempotency key.");
                continue;
            }
            var fullName = (row.name ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(fullName))
            {
                report.AddIssue(rowNum, "name", MigrationIssueSeverity.Error,
                    "Missing name; row rejected.");
                continue;
            }

            // 3) Idempotency — skip if we've already imported this sheet row.
            var externalKey = ExternalKeyPrefix + sheetId;
            var alreadyImported = await _tracker.FindAsync(CollectionName, externalKey, ct);
            if (alreadyImported != null)
            {
                report.AddIssue(rowNum, null, MigrationIssueSeverity.Info,
                    $"Already imported on {alreadyImported.ImportedAt:yyyy-MM-dd HH:mm}Z; skipped.");
                report.Skipped++;
                continue;
            }

            // 4) Normalise phone. We concatenate "+{country}{local}" after
            //    stripping non-digits. The future split (SOW §2.1) will be
            //    loss-free because we never lose the dial code here.
            var phone = NormalisePhone(row.phone_country_code, row.phone);

            // 5) Map contact platform (with warning on unknown).
            var (platform, platformWarning) = MapContactPlatform(row.contact_platform);
            if (platformWarning != null)
            {
                report.AddIssue(rowNum, "contact_platform", MigrationIssueSeverity.Warning, platformWarning);
            }

            // 6) Parse first-entry date and lifetime value (best-effort).
            var firstEntryDate = ParseFlexibleDate(row.first_entry_date);
            var lifetimeValue = ParseDecimalLoose(row.total_gross);

            // 7) Compose entity. Instagram handle is captured in InternalNotes
            //    until we have a dedicated field (filed as Phase-3 polish).
            var notes = ComposeNotes(row.notes, row.instagram);

            var client = new Client
            {
                FullName = fullName,
                Email = string.IsNullOrWhiteSpace(row.email) ? null : row.email!.Trim(),
                PhoneNumber = phone,
                ContactPlatform = platform,
                CountryOfOrigin = string.IsNullOrWhiteSpace(row.country_of_origin)
                    ? "Vietnam"
                    : row.country_of_origin!.Trim(),
                InternalNotes = notes,
                FirstVisitDate = firstEntryDate,
                LifetimeValue = lifetimeValue,
            };

            if (!commit)
            {
                // Dry run: count it as "would-be created", but write nothing
                // (neither the Clients collection nor the import-log sidecar).
                report.Created++;
                continue;
            }

            // 8) Commit.
            await _clients.InsertOneAsync(client, cancellationToken: ct);
            await _tracker.RecordAsync(
                CollectionName,
                externalKey,
                client.Id!,
                notes: $"Imported from sheet row {sheetId}; phone={phone}",
                ct);

            report.Created++;
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    // -----------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------

    /// <summary>
    /// Return <c>"+{country}{local}"</c> after stripping all non-digit chars
    /// from each segment. Empty inputs yield <c>null</c> rather than <c>"+"</c>.
    /// Leading <c>0</c> on the local part (a Vietnamese habit) is dropped to
    /// avoid producing <c>+840xxx</c>.
    /// </summary>
    private static string? NormalisePhone(string? countryCode, string? local)
    {
        var cc = StripNonDigits(countryCode);
        var lc = StripNonDigits(local);

        if (lc.Length == 0)
        {
            return null;
        }

        if (lc.StartsWith('0'))
        {
            lc = lc.TrimStart('0');
        }

        // No country code on file → return the local part as-is so we don't
        // synthesise a wrong dial code. The follow-up split slice will
        // attempt to infer it from the country-of-origin field.
        return cc.Length == 0 ? lc : $"+{cc}{lc}";

        static string StripNonDigits(string? s) =>
            string.IsNullOrEmpty(s)
                ? string.Empty
                : new string(s.Where(char.IsDigit).ToArray());
    }

    private static (string Platform, string? Warning) MapContactPlatform(string? raw)
    {
        var key = (raw ?? string.Empty).Trim();
        if (ContactPlatformMap.TryGetValue(key, out var mapped))
        {
            return (mapped, null);
        }
        return ("NONE", $"Unknown contact_platform '{raw}'; defaulted to NONE.");
    }

    /// <summary>Parses dates the studio sheet might emit. Returns null on failure (no error reported).</summary>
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

    /// <summary>Parses a decimal that may include commas, currency symbols, or whitespace.</summary>
    private static decimal ParseDecimalLoose(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        var stripped = new string(raw.Where(c => char.IsDigit(c) || c == '.' || c == '-').ToArray());
        return decimal.TryParse(stripped, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    /// <summary>Combine the sheet's notes + instagram handle into one InternalNotes string.</summary>
    private static string? ComposeNotes(string? notes, string? instagram)
    {
        var n = (notes ?? string.Empty).Trim();
        var ig = (instagram ?? string.Empty).Trim();

        if (n.Length == 0 && ig.Length == 0) return null;
        if (ig.Length == 0) return n;

        var igLine = ig.StartsWith('@') ? $"IG: {ig}" : $"IG: @{ig}";
        return n.Length == 0 ? igLine : $"{n}\n{igLine}";
    }
}
