using CsvHelper.Configuration;
using CsvHelper;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Csv;
using SoulPilates.Migration.Reporting;
using SoulPilates.Migration.Tracking;
using System.Globalization;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Merges SimplyBook booking data into the Attendance collection.
/// - Bookings that match an existing attendance (same client + date) → enrich
///   with booking time, service level, booking code
/// - SB-only bookings → create new Attendance records (no financial linkage)
/// - Cancelled bookings → import with Status = CANCELLED
///
/// Idempotent via <c>attendance:simplybook:{booking-code}</c>.
/// </summary>
internal sealed class SbBookingMergeCommand(
    IClientsImport clients,
    ISchedulingImport scheduling,
    IMigrationImportTracker tracker) : IMigrationCommand
{
    private const string CollectionName = "Attendances";
    private const string ExternalKeyPrefix = "attendance:simplybook:";

    public string Name => "sb-bookings";

    public string Description => "Merge SimplyBook booking details into Attendance collection.";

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

        List<SbBookingCsvRow> rows;
        try
        {
            using var reader = new StreamReader(csvPath);
            using var csv = new CsvReader(reader, csvConfig);
            rows = csv.GetRecords<SbBookingCsvRow>().ToList();
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Failed to parse CSV ({ex.GetType().Name}): {ex.Message}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        Console.WriteLine($"  Parsed {rows.Count} SimplyBook bookings.");

        // Pre-load all existing clients by name and email for matching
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

        int enriched = 0, created = 0, cancelled = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];
            var rowNum = i + 1;

            var bookingCode = (row.code ?? "").Trim();
            if (string.IsNullOrEmpty(bookingCode))
            {
                report.Skipped++;
                continue;
            }

            // Idempotency
            var externalKey = ExternalKeyPrefix + bookingCode;
            var alreadyImported = await tracker.FindAsync(CollectionName, externalKey, ct);
            if (alreadyImported != null)
            {
                report.Skipped++;
                continue;
            }

            // Parse date
            var dateRaw = (row.date ?? "").Trim();
            var bookingDate = ParseFlexibleDate(dateRaw);
            if (bookingDate == null)
            {
                report.AddIssue(rowNum, "Date", MigrationIssueSeverity.Warning,
                    $"Could not parse date '{dateRaw}'; skipped.");
                report.Skipped++;
                continue;
            }

            // Parse time slot (e.g. "01:00 PM - 02:00 PM")
            var timeRaw = (row.time ?? "").Trim();

            // Map service to format
            var service = (row.service ?? "").Trim();
            var format = service.Contains("Private", StringComparison.OrdinalIgnoreCase) ? "PRIVATE" : "GROUP";

            // Map service provider to difficulty
            var provider = (row.service_provider ?? "").Trim();

            // Resolve client
            var sbClientEmail = (row.client_email ?? "").Trim().ToLowerInvariant();
            var sbClientName = (row.client_name ?? "").Trim();
            Client? matchedClient = null;

            if (!string.IsNullOrEmpty(sbClientEmail))
                clientByEmail.TryGetValue(sbClientEmail, out matchedClient);
            if (matchedClient == null && !string.IsNullOrEmpty(sbClientName))
                clientByNameLower.TryGetValue(sbClientName, out matchedClient);

            var clientId = matchedClient?.Id;
            if (clientId == null)
            {
                report.AddIssue(rowNum, "Client", MigrationIssueSeverity.Warning,
                    $"SB client '{sbClientName}' ({sbClientEmail}) not found in DB. Attendance will have null ClientId.");
            }

            var isCancelled = (row.is_cancelled ?? "").Trim().Equals("Yes", StringComparison.OrdinalIgnoreCase);
            var isAdminCreated = (row.created_by_admin ?? "").Trim().Equals("Yes", StringComparison.OrdinalIgnoreCase);

            // Determine status
            string status;
            if (isCancelled)
            {
                status = "CANCELLED";
                cancelled++;
            }
            else if (bookingDate.Value > DateTime.UtcNow)
            {
                status = "BOOKED"; // future booking
            }
            else
            {
                status = "CHECKED_IN"; // historical non-cancelled = attended
            }

            // Try to match with existing attendance (same client + same date)
            Attendance? existingAttendance = null;
            if (clientId != null && !isCancelled)
            {
                var dayStart = bookingDate.Value.Date;
                var dayEnd = dayStart.AddDays(1);
                existingAttendance = await scheduling.FindBookingAsync(clientId, dayStart, dayEnd, ct);
            }

            if (existingAttendance != null)
            {
                // Enrich existing attendance with SB data
                if (commit)
                {
                    await scheduling.EnrichBookingAsync(existingAttendance, $"SB-{bookingCode}",
                        sbClientEmail, CleanPhone(row.client_phone), !isAdminCreated, ct);
                    await tracker.RecordAsync(CollectionName, externalKey, existingAttendance.Id!,
                        notes: $"SB enrichment: code={bookingCode}, time={timeRaw}, provider={provider}",
                        ct);
                }

                enriched++;
                report.Updated++;
            }
            else
            {
                // New attendance from SimplyBook
                var attendance = new Attendance
                {
                    ClientName = sbClientName,
                    ClientEmail = sbClientEmail,
                    ClientPhone = CleanPhone(row.client_phone),
                    Status = status,
                    BookedAt = bookingDate.Value,
                    BookingReference = $"SB-{bookingCode}",
                    BookingSource = isAdminCreated ? "ADMIN" : "ONLINE",
                    PaymentMethod = isCancelled ? null : "PAY_AT_STUDIO",
                    IsFreeClass = service.Contains("Free", StringComparison.OrdinalIgnoreCase),
                    CountsTowardsCommission = !isCancelled,
                };
                if (!string.IsNullOrWhiteSpace(clientId)) attendance.ClientId = clientId;

                if (!commit)
                {
                    report.Created++;
                    continue;
                }

                await scheduling.InsertAttendanceAsync(attendance, ct);
                await tracker.RecordAsync(CollectionName, externalKey, attendance.Id!,
                    notes: $"SB booking: {sbClientName}, {service}, {dateRaw} {timeRaw}, status={status}",
                    ct);

                report.Created++;
                created++;
            }
        }

        Console.WriteLine($"  Enriched: {enriched}, Created: {created}, Cancelled: {cancelled}");
        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    // -----------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------

    private static DateTime? ParseFlexibleDate(string raw)
    {
        // SB uses dd-MM-yyyy format
        string[] formats =
        {
            "dd-MM-yyyy",
            "yyyy-MM-dd",
            "MM-dd-yyyy",
            "M/d/yyyy",
            "d/M/yyyy",
        };
        if (DateTime.TryParseExact(raw.Trim(), formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            return dt;
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
            return dt;
        return null;
    }

    private static string CleanPhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return raw.Trim().TrimStart('\'').Replace(" ", "");
    }
}
