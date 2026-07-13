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
/// Imports the studio's <c>Packages</c> sheet (mid-flight client packages) into the
/// <see cref="ClientPackage"/> collection, plus synthetic <see cref="PackageLedgerLog"/>
/// entries to keep the ledger balance correct without per-attendance bindings.
///
/// First importer with <b>two cross-collection parents</b>:
///   1. Client lookup via the migration log (<c>client:sheet-row:{client_sheet_id}</c>)
///   2. Product lookup by name match against imported products
///
/// Idempotency: <c>ExternalKey = "package:sheet:{receipt_id}:{package_id}"</c>.
/// </summary>
internal sealed class PackageImportCommand : IMigrationCommand
{
    private const string CollectionName = "ClientPackages";
    private const string ExternalKeyPrefix = "package:sheet:";

    private const string ClientCollectionName = "Clients";
    private const string ClientExternalKeyPrefix = "client:sheet-row:";

    /// <summary>The notes string stamped on every synthetic ledger entry, per SOW \u00a77.1.</summary>
    private const string SyntheticLedgerNote = "Migrated from sheet \u2014 no per-class attendance link";

    private readonly IMongoCollection<ClientPackage> _packages;
    private readonly IMongoCollection<PackageLedgerLog> _ledger;
    private readonly IMongoCollection<Product> _products;
    private readonly IMigrationImportTracker _tracker;

    public PackageImportCommand(MongoDbContext db, IMigrationImportTracker tracker)
    {
        _packages = db.GetCollection<ClientPackage>(CollectionName);
        _ledger = db.GetCollection<PackageLedgerLog>("PackageLedgerLogs");
        _products = db.GetCollection<Product>("Products");
        _tracker = tracker;
    }

    public string Name => "packages";

    public string Description => "Import the sheet's Packages tab (mid-flight client packages).";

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

        // --- Pre-load product lookup table -------------------------------
        // We pull every product into memory once. Product master is small
        // (\u226450 rows) so this avoids per-row Mongo round-trips. Key on the
        // lowercased trimmed name for case-insensitive match.
        var allProducts = await _products.Find(_ => true).ToListAsync(ct);
        var productByName = allProducts
            .GroupBy(p => p.Name.Trim().ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First()); // first wins on dupes

        var csvConfig = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            PrepareHeaderForMatch = args => (args.Header ?? string.Empty).Trim().ToLowerInvariant(),
            MissingFieldFound = null,
            BadDataFound = null,
        };

        List<PackageCsvRow> rows;
        try
        {
            using var reader = new StreamReader(csvPath);
            using var csv = new CsvReader(reader, csvConfig);
            rows = csv.GetRecords<PackageCsvRow>().ToList();
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Failed to parse CSV ({ex.GetType().Name}): {ex.Message}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        var seenInBatch = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];
            var rowNum = i + 1;

            // 1) Required-field gate.
            var receiptId = (row.receipt_id ?? string.Empty).Trim();
            var packageId = (row.package_id ?? string.Empty).Trim();
            var clientSheetId = (row.client_sheet_id ?? string.Empty).Trim();
            var packageType = (row.package_type ?? string.Empty).Trim();

            if (receiptId.Length == 0 || packageId.Length == 0)
            {
                // Filler/placeholder rows with no identifiers — skip silently
                report.Skipped++;
                continue;
            }
            if (clientSheetId.Length == 0)
            {
                // No client reference — skip silently
                report.Skipped++;
                continue;
            }
            if (packageType.Length == 0)
            {
                // Filler/placeholder row with no data — skip silently
                report.Skipped++;
                continue;
            }

            // 2) Idempotency
            var key = ExternalKeyPrefix + receiptId + ":" + packageId;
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

            // 3) Cross-collection lookups -------------------------------------
            // 3a) Client by sheet ID via the migration log.
            var clientKey = ClientExternalKeyPrefix + clientSheetId;
            var clientLog = await _tracker.FindAsync(ClientCollectionName, clientKey, ct);
            if (clientLog == null)
            {
                report.AddIssue(rowNum, "client_sheet_id", MigrationIssueSeverity.Error,
                    $"No imported Client found for client_sheet_id={clientSheetId}. Did you run `clients` first?");
                continue;
            }

            // 3b) Product by name match. We try exact (lowercased) first; then
            //     convert "N Classes" + Class Format → "N {Format} Class Pack".
            var productNameKey = packageType.ToLowerInvariant();
            if (!productByName.TryGetValue(productNameKey, out var product))
            {
                // Fallback: "10 Classes" + format "Group" → "10 Group Class Pack" or "10 Group Class Package"
                var classFormat = (row.class_format ?? "").Trim();
                var candidates = ResolveProductNameCandidates(packageType, classFormat);
                foreach (var candidate in candidates)
                {
                    if (productByName.TryGetValue(candidate.ToLowerInvariant(), out product))
                        break;
                }
            }
            if (product == null)
            {
                report.AddIssue(rowNum, "package_type", MigrationIssueSeverity.Error,
                    $"No imported Product matches package_type='{packageType}'. Did you run `products` first?");
                continue;
            }

            // 4) Field parsing & status resolution.
            var totalCredits = ParseIntLoose(row.total_classes);
            if (totalCredits <= 0)
            {
                report.AddIssue(rowNum, "total_classes", MigrationIssueSeverity.Error,
                    $"total_classes must be positive (got '{row.total_classes}'); row rejected.");
                continue;
            }
            var creditsUsed = Math.Max(0, ParseIntLoose(row.classes_used));
            var creditsRemaining = Math.Max(0, totalCredits - creditsUsed);

            var purchaseDate = ParseFlexibleDate(row.purchase_date) ?? DateTime.UtcNow;
            var expiryDate = ParseFlexibleDate(row.expiry_date)
                ?? purchaseDate.AddDays(product.ValidityDays > 0 ? product.ValidityDays : 90);

            // Status: the SOW computes this rather than trusting the sheet \u2014
            // ensures consistency in MongoDB even if the sheet had stale labels.
            var status = ResolveStatus(creditsRemaining, expiryDate);

            // Format: prefer the CSV's class_format; on blank, fall back to the
            // product's FormatRestriction (e.g. SINGLE_CLASS+PRIVATE \u2192 PRIVATE).
            var format = MapFormat(row.class_format, product.FormatRestriction);

            var fractionalValue = product.BasePrice > 0 && totalCredits > 0
                ? Math.Round(product.BasePrice / totalCredits, 2)
                : 0m;

            var clientPackage = new ClientPackage
            {
                ClientId = clientLog.EntityId,
                Format = format,
                TotalCredits = totalCredits,
                CreditsUsed = creditsUsed,
                CreditsRemaining = creditsRemaining,
                ActivationDate = purchaseDate,
                ExpiryDate = expiryDate,
                Status = status,
                FractionalValuePerClass = fractionalValue,
            };

            // Sheet-status sanity warning \u2014 the receptionist may have a stale
            // "Active" label on a package that's actually completed by our maths.
            var sheetStatus = (row.status ?? string.Empty).Trim().ToUpperInvariant();
            if (sheetStatus.Length > 0 && sheetStatus != status)
            {
                report.AddIssue(rowNum, "status", MigrationIssueSeverity.Warning,
                    $"sheet status='{row.status}' but computed='{status}'; computed value wins.");
            }

            if (!commit)
            {
                report.Created++;
                continue;
            }

            await _packages.InsertOneAsync(clientPackage, cancellationToken: ct);

            // 5) Synthetic ledger entries: 1 PROVISION + N DEDUCTIONs.
            //    These exist purely to keep the running balance consistent;
            //    each one is marked with Notes so we can find them later
            //    if/when we ever back-fit attendance links.
            var ledgerEntries = new List<PackageLedgerLog>(capacity: 1 + creditsUsed)
            {
                new PackageLedgerLog
                {
                    PackageInstanceId = clientPackage.Id!,
                    ActionType = "PROVISION",
                    Amount = totalCredits,
                    ReferenceAttendanceId = null,
                    Timestamp = purchaseDate,
                    Notes = SyntheticLedgerNote,
                },
            };
            for (int j = 0; j < creditsUsed; j++)
            {
                ledgerEntries.Add(new PackageLedgerLog
                {
                    PackageInstanceId = clientPackage.Id!,
                    ActionType = "DEDUCTION",
                    Amount = -1,
                    ReferenceAttendanceId = null,
                    // Synthesised timestamps just need to be ordered after
                    // the provision; we don't have the real attendance dates.
                    Timestamp = purchaseDate.AddSeconds(j + 1),
                    Notes = SyntheticLedgerNote,
                });
            }
            if (ledgerEntries.Count > 0)
            {
                await _ledger.InsertManyAsync(ledgerEntries, cancellationToken: ct);
            }

            await _tracker.RecordAsync(
                CollectionName,
                key,
                clientPackage.Id!,
                notes: $"Imported pkg '{packageType}' for client {clientSheetId}: {creditsUsed}/{totalCredits} used; status={status}",
                ct);

            report.Created++;
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    // -----------------------------------------------------------------
    // Mapping helpers
    // -----------------------------------------------------------------

    private static string ResolveStatus(int remaining, DateTime expiry)
    {
        if (remaining <= 0) return "COMPLETED";
        if (expiry < DateTime.UtcNow) return "EXPIRED";
        return "ACTIVE";
    }

    /// <summary>
    /// Converts Packages sheet shorthand like "10 Classes" + format "Group"
    /// into candidate full product names from the Products sheet.
    /// Returns multiple candidates since naming is inconsistent (Pack vs Package).
    /// </summary>
    private static string[] ResolveProductNameCandidates(string packageType, string classFormat)
    {
        // Strip "Classes" suffix to get the count part
        var lower = packageType.Trim().ToLowerInvariant();
        if (!lower.EndsWith("classes")) return Array.Empty<string>();
        var countPart = lower.Replace("classes", "").Trim();
        if (!int.TryParse(countPart, out var count) || count <= 0) return Array.Empty<string>();

        var format = classFormat.Trim();
        if (string.IsNullOrEmpty(format)) format = "Group"; // default

        return new[]
        {
            $"{count} {format} Class Pack",
            $"{count} {format} Class Package",
        };
    }

    /// <summary>Maps CSV class_format to the entity enum string. Falls back to product's FormatRestriction on blank.</summary>
    private static string MapFormat(string? raw, string? productFallback)
    {
        var key = (raw ?? string.Empty).Trim().ToUpperInvariant();
        if (key == "GROUP" || key == "PRIVATE")
        {
            return key;
        }
        // Fallback: the product's FormatRestriction may itself be GROUP/PRIVATE.
        var fb = (productFallback ?? string.Empty).Trim().ToUpperInvariant();
        if (fb == "GROUP" || fb == "PRIVATE")
        {
            return fb;
        }
        return "GROUP"; // sensible default for class packages
    }

    private static int ParseIntLoose(string? raw, int defaultValue = 0)
    {
        if (string.IsNullOrWhiteSpace(raw)) return defaultValue;
        var stripped = new string(raw.Where(c => char.IsDigit(c) || c == '-').ToArray());
        return int.TryParse(stripped, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : defaultValue;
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
