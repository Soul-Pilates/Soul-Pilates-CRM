using CsvHelper.Configuration;
using CsvHelper;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Csv;
using SoulPilates.Migration.Reporting;
using SoulPilates.Migration.Tracking;
using System.Globalization;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Merges SimplyBook client data into the existing Clients collection.
/// Two-pass:
///   1) Match SB clients to existing sheet-imported clients by name (case-insensitive).
///      Enrich missing email/phone/country fields.
///   2) Import SB-only clients (no match) as new Client records.
///
/// Low-confidence matches are logged as warnings for manual review.
/// Idempotent via <c>client:simplybook:{email-lowercased}</c>.
/// </summary>
internal sealed class SbClientMergeCommand(IClientsImport clients, IMigrationImportTracker tracker) : IMigrationCommand
{
    private const string CollectionName = "Clients";
    private const string ExternalKeyPrefix = "client:simplybook:";

    public string Name => "sb-clients";

    public string Description => "Merge SimplyBook client data (enrich existing + import new).";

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

        List<SbClientCsvRow> rows;
        try
        {
            using var reader = new StreamReader(csvPath);
            using var csv = new CsvReader(reader, csvConfig);
            rows = csv.GetRecords<SbClientCsvRow>().ToList();
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Failed to parse CSV ({ex.GetType().Name}): {ex.Message}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        Console.WriteLine($"  Parsed {rows.Count} SimplyBook clients.");

        // Pre-load all existing clients for matching
        var existingClients = await clients.ListClientsAsync(ct);
        var clientByNameLower = new Dictionary<string, Client>(StringComparer.OrdinalIgnoreCase);
        var clientByEmail = new Dictionary<string, Client>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in existingClients)
        {
            if (!string.IsNullOrWhiteSpace(c.FullName))
                clientByNameLower.TryAdd(c.FullName.Trim(), c);
            if (!string.IsNullOrWhiteSpace(c.Email))
                clientByEmail.TryAdd(c.Email.Trim(), c);
        }

        int enriched = 0, created = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];
            var rowNum = i + 1;

            var sbName = (row.name ?? "").Trim();
            var sbEmail = (row.email ?? "").Trim().ToLowerInvariant();
            var sbPhone = CleanPhone(row.phone);
            var sbCountry = (row.address ?? "").Trim();

            if (string.IsNullOrEmpty(sbName) && string.IsNullOrEmpty(sbEmail))
            {
                report.Skipped++;
                continue;
            }

            // Idempotency
            var externalKey = ExternalKeyPrefix + (string.IsNullOrEmpty(sbEmail) ? sbName.ToLowerInvariant() : sbEmail);
            var alreadyImported = await tracker.FindAsync(CollectionName, externalKey, ct);
            if (alreadyImported != null)
            {
                report.Skipped++;
                continue;
            }

            // Try to match: email first (highest confidence), then name
            Client? match = null;
            string matchConfidence = "NONE";

            if (!string.IsNullOrEmpty(sbEmail) && clientByEmail.TryGetValue(sbEmail, out var emailMatch))
            {
                match = emailMatch;
                matchConfidence = "EMAIL";
            }
            else if (!string.IsNullOrEmpty(sbName) && clientByNameLower.TryGetValue(sbName, out var nameMatch))
            {
                match = nameMatch;
                // Check if it's a first-name-only match (low confidence)
                var sbNameParts = sbName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var existingNameParts = (match.FullName ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (sbNameParts.Length == 1 || existingNameParts.Length == 1)
                {
                    matchConfidence = "FIRST_NAME_ONLY";
                }
                else
                {
                    matchConfidence = "FULL_NAME";
                }
            }

            if (match != null)
            {
                // Enrich existing client with missing data
                string? email = null, phone = null, country = null;
                var enrichDetails = new List<string>();

                if (string.IsNullOrWhiteSpace(match.Email) && !string.IsNullOrEmpty(sbEmail))
                {
                    email = sbEmail;
                    enrichDetails.Add($"email={sbEmail}");
                }
                if (string.IsNullOrWhiteSpace(match.PhoneNumber) && !string.IsNullOrEmpty(sbPhone))
                {
                    phone = sbPhone;
                    enrichDetails.Add($"phone={sbPhone}");
                }
                if (string.IsNullOrWhiteSpace(match.CountryOfOrigin) && !string.IsNullOrEmpty(sbCountry))
                {
                    country = sbCountry;
                    enrichDetails.Add($"country={sbCountry}");
                }

                if (matchConfidence == "FIRST_NAME_ONLY")
                {
                    report.AddIssue(rowNum, "Name", MigrationIssueSeverity.Warning,
                        $"LOW CONFIDENCE: SB '{sbName}' matched existing '{match.FullName}' by first name only. " +
                        $"SB email={sbEmail}, SB phone={sbPhone}. Manual review recommended.");
                }

                if (enrichDetails.Count > 0 && commit)
                {
                    await clients.EnrichAsync(match.Id!, email, phone, country, ct);
                }

                if (enrichDetails.Count > 0)
                {
                    enriched++;
                    report.Updated++;
                    report.AddIssue(rowNum, null, MigrationIssueSeverity.Info,
                        $"Enriched '{match.FullName}' ({matchConfidence}): {string.Join(", ", enrichDetails)}");
                }
                else
                {
                    report.Skipped++;
                }

                if (commit)
                {
                    await tracker.RecordAsync(
                        CollectionName,
                        externalKey,
                        match.Id!,
                        notes: $"SB merge: {matchConfidence} match → enriched [{string.Join(", ", enrichDetails)}]",
                        ct);
                }
            }
            else
            {
                // New client from SimplyBook
                var newClient = new Client
                {
                    FullName = sbName,
                    Email = string.IsNullOrEmpty(sbEmail) ? null : sbEmail,
                    PhoneNumber = string.IsNullOrEmpty(sbPhone) ? null : sbPhone,
                    CountryOfOrigin = string.IsNullOrEmpty(sbCountry) ? null : sbCountry,
                    Tags = new List<string> { "simplybook" },
                    InternalNotes = "Imported from SimplyBook — booking-only client (no purchase history in sheet).",
                };

                if (!commit)
                {
                    report.Created++;
                    continue;
                }

                await clients.InsertClientAsync(newClient, ct);
                await tracker.RecordAsync(
                    CollectionName,
                    externalKey,
                    newClient.Id!,
                    notes: $"SB new client: {sbName}, email={sbEmail}",
                    ct);

                // Add to lookup for subsequent duplicate detection within this batch
                if (!string.IsNullOrEmpty(sbName))
                    clientByNameLower.TryAdd(sbName, newClient);
                if (!string.IsNullOrEmpty(sbEmail))
                    clientByEmail.TryAdd(sbEmail, newClient);

                report.Created++;
                created++;
            }
        }

        Console.WriteLine($"  Enriched: {enriched}, Created: {created}");
        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    /// <summary>
    /// Clean the SimplyBook phone format. SB prefixes with <c>'+</c> (apostrophe + plus).
    /// We strip the apostrophe and keep the <c>+</c> for E.164 compatibility.
    /// </summary>
    private static string CleanPhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var cleaned = raw.Trim().TrimStart('\'');
        // Remove spaces for normalization
        return cleaned.Replace(" ", "");
    }
}
