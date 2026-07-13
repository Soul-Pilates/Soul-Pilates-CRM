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
/// Imports the studio's <c>Income Log</c> sheet into the <see cref="Invoice"/>
/// and <see cref="InvoiceLine"/> collections. Each row in the CSV is one invoice
/// line. Rows sharing the same <c>Receipt ID</c> are grouped into a single
/// <see cref="Invoice"/>. A companion <see cref="Payment"/> record is created
/// for each invoice (all historical invoices are fully PAID).
///
/// Idempotent on re-run via <see cref="IMigrationImportTracker"/> keyed by
/// <c>income:sheet:{receipt_id}</c>.
/// </summary>
internal sealed class IncomeImportCommand : IMigrationCommand
{
    private const string InvoiceCollectionName = "Invoices";
    private const string PaymentCollectionName = "Payments";
    private const string ExternalKeyPrefix = "income:sheet:";

    private readonly IMongoCollection<Invoice> _invoices;
    private readonly IMongoCollection<Payment> _payments;
    private readonly IMongoCollection<Product> _products;
    private readonly IMongoCollection<MigrationImportLog> _migrationLogs;
    private readonly IMongoCollection<User> _users;
    private readonly IMigrationImportTracker _tracker;

    public IncomeImportCommand(MongoDbContext db, IMigrationImportTracker tracker)
    {
        _invoices = db.GetCollection<Invoice>(InvoiceCollectionName);
        _payments = db.GetCollection<Payment>(PaymentCollectionName);
        _products = db.GetCollection<Product>("Products");
        _migrationLogs = db.GetCollection<MigrationImportLog>("MigrationImportLog");
        _users = db.GetCollection<User>("Users");
        _tracker = tracker;
    }

    public string Name => "incomes";

    public string Description => "Import the sheet's Income Log tab → Invoices + Payments.";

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

        // Resolve admin user for Payment.LoggedByUserId
        var adminUser = await _users.Find(u => u.Email == "admin@soulpilates.com.vn").FirstOrDefaultAsync(ct);
        if (adminUser == null)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                "Admin user 'admin@soulpilates.com.vn' not found. Run the API first to seed.");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        // Pre-load all products by name for fast lookup
        var allProducts = await _products.Find(_ => true).ToListAsync(ct);
        var productByName = new Dictionary<string, Product>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in allProducts)
        {
            if (!string.IsNullOrWhiteSpace(p.Name))
                productByName.TryAdd(p.Name.Trim(), p);
        }

        // Pre-load client migration logs for fast client ID resolution
        var clientLogs = await _migrationLogs.Find(l => l.CollectionName == "Clients").ToListAsync(ct);
        var clientIdBySheetId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var log in clientLogs)
        {
            // ExternalKey format: "client:sheet-row:{sheetId}"
            var parts = log.ExternalKey.Split(':');
            if (parts.Length >= 3)
            {
                var sheetId = parts[2]; // the sheet row number
                clientIdBySheetId.TryAdd(sheetId, log.EntityId);
            }
        }

        var csvConfig = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            PrepareHeaderForMatch = args => (args.Header ?? string.Empty).Trim().ToLowerInvariant(),
            MissingFieldFound = null,
            BadDataFound = null,
        };

        List<IncomeCsvRow> rows;
        try
        {
            using var reader = new StreamReader(csvPath);
            using var csv = new CsvReader(reader, csvConfig);
            rows = csv.GetRecords<IncomeCsvRow>().ToList();
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Failed to parse CSV ({ex.GetType().Name}): {ex.Message}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        Console.WriteLine($"  Parsed {rows.Count} raw CSV rows.");

        // Filter to revenue rows (non-empty Receipt ID + non-zero Total)
        var revenueRows = new List<(int RowNum, IncomeCsvRow Row)>();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var receiptId = (row.receipt_id ?? "").Trim();
            var totalRaw = (row.total ?? "").Trim();

            if (string.IsNullOrEmpty(receiptId)) continue;

            var totalVal = ParseDecimalLoose(totalRaw);
            if (totalVal <= 0)
            {
                // This is a merchandise cross-ref row with Total=0 — skip
                report.Skipped++;
                continue;
            }

            revenueRows.Add((i + 1, row));
        }

        Console.WriteLine($"  Revenue rows (non-zero Total): {revenueRows.Count}");

        // Group by Receipt ID → one Invoice per receipt
        var groups = revenueRows
            .GroupBy(r => (r.Row.receipt_id ?? "").Trim())
            .ToList();

        Console.WriteLine($"  Unique Receipt IDs → {groups.Count} invoices to create.");

        int invoiceSeq = 0;
        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            var receiptId = group.Key;
            var firstRow = group.First();

            // Idempotency check
            var externalKey = ExternalKeyPrefix + receiptId;
            var alreadyImported = await _tracker.FindAsync(InvoiceCollectionName, externalKey, ct);
            if (alreadyImported != null)
            {
                report.AddIssue(firstRow.RowNum, null, MigrationIssueSeverity.Info,
                    $"Receipt #{receiptId} already imported; skipped.");
                report.Skipped++;
                continue;
            }

            // Resolve client
            var clientSheetId = (firstRow.Row.client_id ?? "").Trim();
            string? clientId = null;
            if (!string.IsNullOrEmpty(clientSheetId))
            {
                clientIdBySheetId.TryGetValue(clientSheetId, out clientId);
                if (clientId == null)
                {
                    report.AddIssue(firstRow.RowNum, "Client ID", MigrationIssueSeverity.Warning,
                        $"Client sheet ID '{clientSheetId}' not found in migration log. Invoice will have null ClientId.");
                }
            }

            // Parse the invoice date
            var dateRaw = (firstRow.Row.date ?? "").Trim();
            var issueDate = ParseFlexibleDate(dateRaw) ?? DateTime.UtcNow;

            // Build invoice lines
            var lines = new List<InvoiceLine>();
            decimal totalGross = 0;
            decimal totalDiscount = 0;
            decimal totalTax = 0;
            decimal totalNet = 0;

            foreach (var (rowNum, row) in group)
            {
                var productName = (row.product ?? "").Trim();
                string? productId = null;
                string? productType = null;

                if (!string.IsNullOrEmpty(productName) && productByName.TryGetValue(productName, out var product))
                {
                    productId = product.Id;
                    productType = product.Type;
                }
                else if (!string.IsNullOrEmpty(productName))
                {
                    report.AddIssue(rowNum, "Product", MigrationIssueSeverity.Warning,
                        $"Product '{productName}' not found in DB. Line will have null ProductId.");
                }

                var qty = ParseIntLoose(row.qty, 1);
                var unitPrice = ParseDecimalLoose(row.unit_price);
                var discount = ParseDecimalLoose(row.discount);
                var subtotal = ParseDecimalLoose(row.subtotal);
                var tax = ParseDecimalLoose(row.tax);
                var lineTotal = ParseDecimalLoose(row.total);

                // If subtotal is 0 but we have unitPrice*qty, compute it
                if (subtotal == 0 && unitPrice > 0)
                    subtotal = unitPrice * qty;

                var line = new InvoiceLine
                {
                    ProductId = productId,
                    ProductTypeSnapshot = productType,
                    Quantity = qty,
                    UnitPrice = unitPrice,
                    LineDiscount = discount,
                    LineTotal = lineTotal,
                };
                lines.Add(line);

                totalGross += unitPrice * qty;
                totalDiscount += discount;
                totalTax += tax;
                totalNet += lineTotal;
            }

            // Build the invoice number — format: SP-MIG-{YYMMDD}-{sequence}
            invoiceSeq++;
            var invoiceNumber = $"SP-MIG-{issueDate:yyMMdd}-{invoiceSeq:D4}";

            var paymentMethod = MapPaymentMethod((firstRow.Row.payment_method ?? "").Trim());

            var invoice = new Invoice
            {
                InvoiceNumber = invoiceNumber,
                ClientId = clientId,
                IssueDate = issueDate,
                Lines = lines,
                TotalGross = totalGross,
                TotalDiscount = totalDiscount,
                TotalTax = totalTax,
                TotalNet = totalNet,
                Status = "PAID",
                Notes = string.IsNullOrWhiteSpace(firstRow.Row.notes) ? null : firstRow.Row.notes!.Trim(),
            };

            if (!commit)
            {
                report.Created++;
                continue;
            }

            await _invoices.InsertOneAsync(invoice, cancellationToken: ct);

            // Create matching Payment record (all historical invoices are fully paid)
            var payment = new Payment
            {
                InvoiceId = invoice.Id!,
                PaymentDate = issueDate,
                AmountPaid = totalNet,
                PaymentMethod = paymentMethod,
                LoggedByUserId = adminUser.Id!,
            };
            await _payments.InsertOneAsync(payment, cancellationToken: ct);

            await _tracker.RecordAsync(
                InvoiceCollectionName,
                externalKey,
                invoice.Id!,
                notes: $"Receipt #{receiptId} → {lines.Count} line(s), net={totalNet:N0} VND, client sheet ID={clientSheetId}",
                ct);

            report.Created++;
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    // -----------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------

    private static string MapPaymentMethod(string raw)
    {
        var key = raw.ToUpperInvariant().Replace(" ", "_").Replace("-", "_");
        return key switch
        {
            "CASH" => "CASH",
            "CARD" or "CREDIT_CARD" or "DEBIT_CARD" => "CARD",
            "BANK_TRANSFER" or "BANK" or "TRANSFER" => "BANK_TRANSFER",
            "STRIPE" => "STRIPE",
            "MOMO" => "MOMO",
            "ZALO_PAY" or "ZALO" => "ZALO_PAY",
            _ => "CASH", // default for legacy data
        };
    }

    private static DateTime? ParseFlexibleDate(string raw)
    {
        string[] formats =
        {
            "yyyy-MM-dd",
            "M/d/yyyy",
            "MM/dd/yyyy",
            "MM-dd-yyyy",
            "M-dd-yyyy",
            "M-d-yyyy",
            "d/M/yyyy",
            "dd/MM/yyyy",
        };
        if (DateTime.TryParseExact(raw.Trim(), formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            return dt;
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
            return dt;
        return null;
    }

    private static decimal ParseDecimalLoose(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0m;
        var stripped = new string(raw.Where(c => char.IsDigit(c) || c == '.' || c == '-').ToArray());
        return decimal.TryParse(stripped, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0m;
    }

    private static int ParseIntLoose(string? raw, int defaultVal = 0)
    {
        if (string.IsNullOrWhiteSpace(raw)) return defaultVal;
        var stripped = new string(raw.Where(c => char.IsDigit(c) || c == '-').ToArray());
        return int.TryParse(stripped, out var v) ? v : defaultVal;
    }
}
