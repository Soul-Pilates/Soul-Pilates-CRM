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
/// Imports the studio's <c>Expense Log</c> sheet into the <see cref="Expense"/>
/// collection. Idempotent on re-run via the <see cref="IMigrationImportTracker"/>
/// keyed by <c>expense:sheet:{date}:{description}:{amount}</c>.
///
/// Cross-collection lookup: <see cref="Expense.EnteredByUserId"/> is resolved
/// once at startup against the seeded admin (<c>admin@soulpilates.com.vn</c>);
/// rows are abandoned if the admin doesn't exist.
/// </summary>
internal sealed class ExpenseImportCommand : IMigrationCommand
{
    private const string CollectionName = "Expenses";
    private const string ExternalKeyPrefix = "expense:sheet:";
    private const string AdminEmail = "admin@soulpilates.com.vn";

    /// <summary>
    /// Studio staff names (case-insensitive). When a row's <c>payee</c> matches
    /// one of these, <see cref="Expense.PaidBy"/> is set to <c>STAFF</c> with
    /// the original casing preserved as <see cref="Expense.StaffName"/>.
    /// Source: SOW \u00a712.6.
    /// </summary>
    private static readonly HashSet<string> StaffPayees = new(StringComparer.OrdinalIgnoreCase)
    {
        "Santino",
        "Tuan",
        "Nhi",
        "Phong",
        "Linna",
        "Monty",
    };

    private readonly IMongoCollection<Expense> _expenses;
    private readonly IMongoCollection<User> _users;
    private readonly IMigrationImportTracker _tracker;

    public ExpenseImportCommand(MongoDbContext db, IMigrationImportTracker tracker)
    {
        _expenses = db.GetCollection<Expense>(CollectionName);
        _users = db.GetCollection<User>("Users");
        _tracker = tracker;
    }

    public string Name => "expenses";

    public string Description => "Import the sheet's Expense Log tab.";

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

        // Resolve the admin user up front. If they don't exist we abort the
        // whole batch with a single Error issue (rather than spamming N copies).
        // The admin seeder runs on API startup, so this only fires if the
        // migration tool is run before the API has ever booted.
        var adminUser = await _users.Find(u => u.Email == AdminEmail).FirstOrDefaultAsync(ct);
        if (adminUser == null)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Admin user '{AdminEmail}' not found. Run the API at least once so the AdminSeederHostedService creates the user, then retry.");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }
        var enteredByUserId = adminUser.Id!;

        var csvConfig = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            PrepareHeaderForMatch = args => (args.Header ?? string.Empty).Trim().ToLowerInvariant(),
            MissingFieldFound = null,
            BadDataFound = null,
        };

        List<ExpenseCsvRow> rows;
        try
        {
            using var reader = new StreamReader(csvPath);
            using var csv = new CsvReader(reader, csvConfig);
            rows = csv.GetRecords<ExpenseCsvRow>().ToList();
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Failed to parse CSV ({ex.GetType().Name}): {ex.Message}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        // Batch dedupe — same-key rows in a single CSV collapse to one row.
        var seenInBatch = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];
            var rowNum = i + 1;

            // 1) Required-field validation. Missing date, description or amount
            //    means we can't form an idempotency key — hard error.
            var dateRaw = (row.date ?? string.Empty).Trim();
            var description = (row.description ?? string.Empty).Trim();
            var amountRaw = (row.amount ?? string.Empty).Trim();

            if (string.IsNullOrEmpty(dateRaw))
            {
                report.AddIssue(rowNum, "date", MigrationIssueSeverity.Error, "Missing date; row rejected.");
                continue;
            }
            if (string.IsNullOrEmpty(description))
            {
                report.AddIssue(rowNum, "description", MigrationIssueSeverity.Error, "Missing description; row rejected.");
                continue;
            }
            if (string.IsNullOrEmpty(amountRaw))
            {
                report.AddIssue(rowNum, "amount", MigrationIssueSeverity.Error, "Missing amount; row rejected.");
                continue;
            }

            // 2) Parse the date. Sheet has mixed formats; we try the SOW-listed
            //    M/d/yyyy and yyyy-MM-dd first, then a fallback set.
            var dateIncurred = ParseFlexibleDate(dateRaw);
            if (dateIncurred == null)
            {
                report.AddIssue(rowNum, "date", MigrationIssueSeverity.Error,
                    $"Could not parse date '{dateRaw}'; row rejected.");
                continue;
            }

            // 3) Idempotency key. We normalise the date to ISO so two
            //    differently-formatted-but-same-date rows still match.
            var key = ExternalKeyPrefix
                + dateIncurred.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                + ":" + description
                + ":" + amountRaw;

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

            // 4) Build the entity.
            var amount = ParseDecimalLoose(amountRaw);

            var (paidBy, staffName) = MapPayee(row.payee);
            var type = ResolveType(row.type, row.is_cogs);

            var expense = new Expense
            {
                DateIncurred = dateIncurred.Value,
                Category = string.IsNullOrWhiteSpace(row.category) ? "Other" : row.category!.Trim(),
                Description = description,
                Amount = amount,
                Type = type,
                PaidBy = paidBy,
                StaffName = staffName,
                EnteredByUserId = enteredByUserId,
                Frequency = MapFrequency(row.frequency),
                PaymentMethod = MapPaymentMethod(row.payment_method),
                PaidStatus = MapPaidStatus(row.paid_status),
                OutstandingAmount = ParseDecimalLoose(row.outstanding_amount),
                VendorName = string.IsNullOrWhiteSpace(row.vendor) ? null : row.vendor!.Trim(),
            };

            // 5) Defensive: if PaidStatus says PAID but Outstanding > 0, snap
            //    Outstanding to 0. The opposite (PaidStatus=NOT_PAID + Outstanding=0)
            //    we leave alone — the receptionist may track a future obligation
            //    without an immediate cash impact.
            if (expense.PaidStatus == "PAID" && expense.OutstandingAmount > 0)
            {
                report.AddIssue(rowNum, "outstanding_amount", MigrationIssueSeverity.Warning,
                    $"paid_status=PAID but outstanding_amount>{expense.OutstandingAmount}; outstanding zeroed.");
                expense.OutstandingAmount = 0;
            }

            if (!commit)
            {
                report.Created++;
                continue;
            }

            await _expenses.InsertOneAsync(expense, cancellationToken: ct);
            await _tracker.RecordAsync(
                CollectionName,
                key,
                expense.Id!,
                notes: $"Imported '{description}' \u00a0\u2014 {expense.Type}/{paidBy}; amount={amount}",
                ct);

            report.Created++;
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    // -----------------------------------------------------------------
    // Mapping helpers
    // -----------------------------------------------------------------

    /// <summary>
    /// Resolve the expense Type from the CSV's "Type" column (CapEx/OpEx)
    /// and the "Is COGS" flag. "CapEx" in Type → CAPEX; else if Is COGS=Y → COGS;
    /// else → OPEX.
    /// </summary>
    private static string ResolveType(string? typeColumn, string? cogsFlag)
    {
        var typeVal = (typeColumn ?? string.Empty).Trim();
        if (typeVal.Equals("CapEx", StringComparison.OrdinalIgnoreCase)) return "CAPEX";
        if (IsYes(cogsFlag)) return "COGS";
        return "OPEX";
    }

    /// <summary>True for <c>Y</c>, <c>Yes</c>, <c>True</c>, <c>1</c> (case-insensitive).</summary>
    private static bool IsYes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var v = raw.Trim().ToUpperInvariant();
        return v is "Y" or "YES" or "TRUE" or "1";
    }

    private static (string paidBy, string? staffName) MapPayee(string? payee)
    {
        var trimmed = (payee ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return ("COMPANY", null);
        }
        if (StaffPayees.Contains(trimmed))
        {
            // Preserve original casing (the sheet's spelling) on StaffName so
            // the receptionist sees the familiar name.
            return ("STAFF", trimmed);
        }
        return ("COMPANY", null);
    }

    private static string MapFrequency(string? raw)
    {
        var key = (raw ?? string.Empty).Trim().ToUpperInvariant().Replace("-", "_").Replace(" ", "_");
        return key switch
        {
            "MONTHLY" => "MONTHLY",
            "YEARLY" or "ANNUAL" or "ANNUALLY" => "YEARLY",
            "ONE_TIME" or "ONETIME" or "ONCE" or "" => "ONE_TIME",
            _ => "ONE_TIME",
        };
    }

    private static string MapPaymentMethod(string? raw)
    {
        var key = (raw ?? string.Empty).Trim().ToUpperInvariant().Replace(" ", "_").Replace("-", "_");
        return key switch
        {
            "CASH" => "CASH",
            "CARD" or "CREDIT_CARD" or "DEBIT_CARD" => "CARD",
            "BANK" or "BANK_TRANSFER" or "TRANSFER" or "WIRE" => "BANK_TRANSFER",
            "OTHER" or "" => "OTHER",
            _ => "OTHER",
        };
    }

    private static string MapPaidStatus(string? raw)
    {
        var key = (raw ?? string.Empty).Trim().ToUpperInvariant().Replace(" ", "_");
        return key switch
        {
            "PAID" => "PAID",
            "NOT_PAID" or "UNPAID" or "OUTSTANDING" => "NOT_PAID",
            "" => "PAID", // sensible default when the sheet's blank
            _ => "PAID",
        };
    }

    private static DateTime? ParseFlexibleDate(string raw)
    {
        // SOW-listed primary formats first, then a tolerant fallback set.
        string[] formats =
        {
            "M/d/yyyy",
            "yyyy-MM-dd",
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

    private static decimal ParseDecimalLoose(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0m;
        var stripped = new string(raw.Where(c => char.IsDigit(c) || c == '.' || c == '-').ToArray());
        return decimal.TryParse(stripped, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0m;
    }
}
