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
/// Merges SimplyBook booking data into the Attendance collection.
/// - Bookings that match an existing attendance (same client + date) → enrich
///   with booking time, service level, booking code
/// - SB-only bookings → create new Attendance records (no financial linkage)
/// - Cancelled bookings → import with Status = CANCELLED
///
/// Idempotent via <c>attendance:simplybook:{booking-code}</c>.
/// </summary>
internal sealed class SbBookingMergeCommand : IMigrationCommand
{
    private const string CollectionName = "Attendances";
    private const string ExternalKeyPrefix = "attendance:simplybook:";

    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IMongoCollection<Client> _clients;
    private readonly IMigrationImportTracker _tracker;

    public SbBookingMergeCommand(MongoDbContext db, IMigrationImportTracker tracker)
    {
        _attendances = db.GetCollection<Attendance>(CollectionName);
        _clients = db.GetCollection<Client>("Clients");
        _tracker = tracker;
    }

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
        var existingClients = await _clients.Find(_ => true).ToListAsync(ct);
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
            var alreadyImported = await _tracker.FindAsync(CollectionName, externalKey, ct);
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
                existingAttendance = await _attendances.Find(a =>
                    a.ClientId == clientId &&
                    a.BookedAt >= dayStart && a.BookedAt < dayEnd &&
                    a.Status != "CANCELLED"
                ).FirstOrDefaultAsync(ct);
            }

            if (existingAttendance != null)
            {
                // Enrich existing attendance with SB data
                var updates = Builders<Attendance>.Update
                    .Set(a => a.BookingReference, string.IsNullOrWhiteSpace(existingAttendance.BookingReference)
                        ? $"SB-{bookingCode}"
                        : existingAttendance.BookingReference)
                    .Set(a => a.ClientEmail, string.IsNullOrWhiteSpace(existingAttendance.ClientEmail) ? sbClientEmail : existingAttendance.ClientEmail)
                    .Set(a => a.ClientPhone, string.IsNullOrWhiteSpace(existingAttendance.ClientPhone) ? CleanPhone(row.client_phone) : existingAttendance.ClientPhone);

                if (!isAdminCreated && existingAttendance.BookingSource == "ADMIN")
                {
                    updates = updates.Set(a => a.BookingSource, "ONLINE");
                }

                if (commit)
                {
                    await _attendances.UpdateOneAsync(a => a.Id == existingAttendance.Id, updates, cancellationToken: ct);
                    await _tracker.RecordAsync(CollectionName, externalKey, existingAttendance.Id!,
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
                    ClientId = clientId,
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

                if (!commit)
                {
                    report.Created++;
                    continue;
                }

                await _attendances.InsertOneAsync(attendance, cancellationToken: ct);
                await _tracker.RecordAsync(CollectionName, externalKey, attendance.Id!,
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
