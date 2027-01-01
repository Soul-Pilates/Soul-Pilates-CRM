using CsvHelper.Configuration;
using CsvHelper;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Csv;
using SoulPilates.Migration.Reporting;
using SoulPilates.Migration.Tracking;
using System.Globalization;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Imports the studio's <c>Merchandise</c> sheet into <see cref="Invoice"/>
/// + <see cref="Payment"/> collections. Each row is a separate merchandise
/// sale (grip socks etc.) that becomes one Invoice with one or more InvoiceLines.
///
/// These are the 3,960,000 VND that the Income Log doesn't capture (its
/// merchandise cross-ref rows have Total=0).
///
/// Idempotent via <c>merch:sheet:{receipt_id}:{date}</c>.
/// </summary>
internal sealed class MerchSaleImportCommand(
    ICatalogImport catalog,
    IIdentityImport identity,
    IBillingImport billing,
    IPaymentsImport payments,
    IMigrationImportTracker tracker) : IMigrationCommand
{
    private const string InvoiceCollectionName = "Invoices";
    private const string ExternalKeyPrefix = "merch:sheet:";

    public string Name => "merch";

    public string Description => "Import the sheet's Merchandise tab → merchandise Invoices + Payments.";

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

        var adminUser = await identity.FindByEmailAsync("admin@soulpilates.com.vn", ct);
        if (adminUser == null)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                "Admin user not found. Run the API first to seed.");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        // Pre-load products + client migration logs
        var allProducts = await catalog.ListProductsAsync(ct);
        var productByName = new Dictionary<string, Product>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in allProducts)
            if (!string.IsNullOrWhiteSpace(p.Name))
                productByName.TryAdd(p.Name.Trim(), p);

        var clientLogs = await tracker.ForCollectionAsync("Clients", ct);
        var clientIdBySheetId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var log in clientLogs)
        {
            var parts = log.ExternalKey.Split(':');
            if (parts.Length >= 3)
                clientIdBySheetId.TryAdd(parts[2], log.EntityId);
        }

        var csvConfig = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            PrepareHeaderForMatch = args => (args.Header ?? string.Empty).Trim().ToLowerInvariant(),
            MissingFieldFound = null,
            BadDataFound = null,
        };

        List<MerchSaleCsvRow> rows;
        try
        {
            using var reader = new StreamReader(csvPath);
            using var csv = new CsvReader(reader, csvConfig);
            rows = csv.GetRecords<MerchSaleCsvRow>().ToList();
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Failed to parse CSV ({ex.GetType().Name}): {ex.Message}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        Console.WriteLine($"  Parsed {rows.Count} merchandise rows.");

        int seq = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];
            var rowNum = i + 1;

            var receiptId = (row.receipt_id ?? "").Trim();
            var dateRaw = (row.date ?? "").Trim();
            var totalRaw = (row.total_amount ?? "").Trim();

            if (string.IsNullOrEmpty(receiptId) || string.IsNullOrEmpty(dateRaw))
            {
                report.Skipped++;
                continue;
            }

            var totalAmount = ParseDecimalLoose(totalRaw);
            if (totalAmount <= 0)
            {
                report.Skipped++;
                continue;
            }

            var externalKey = ExternalKeyPrefix + receiptId + ":" + dateRaw;
            var alreadyImported = await tracker.FindAsync(InvoiceCollectionName, externalKey, ct);
            if (alreadyImported != null)
            {
                report.Skipped++;
                continue;
            }

            var issueDate = ParseFlexibleDate(dateRaw) ?? DateTime.UtcNow;

            // Resolve client
            var clientSheetId = (row.client_id ?? "").Trim();
            clientIdBySheetId.TryGetValue(clientSheetId, out var clientId);

            // Resolve product
            var productName = (row.product ?? "").Trim();
            productByName.TryGetValue(productName, out var product);

            // Build invoice line(s) — one line per variant with non-zero qty
            var lines = new List<InvoiceLine>();
            var unitPrice = ParseDecimalLoose(row.unit_price);
            var discount = ParseDecimalLoose(row.discount);

            void AddVariantLine(string? variantName, string? variantQtyRaw)
            {
                var qty = ParseIntLoose(variantQtyRaw);
                if (qty <= 0) return;
                lines.Add(new InvoiceLine
                {
                    ProductTypeSnapshot = "MERCHANDISE",
                    Quantity = qty,
                    UnitPrice = unitPrice,
                    LineDiscount = 0,
                    LineTotal = unitPrice * qty,
                });
            }

            AddVariantLine(row.variant_1, row.variant_1_qty);
            AddVariantLine(row.variant_2, row.variant_2_qty);
            AddVariantLine(row.variant_3, row.variant_3_qty);

            // If no variant lines, use total quantity as a single line
            if (lines.Count == 0)
            {
                var totalQty = ParseIntLoose(row.total_quantity, 1);
                lines.Add(new InvoiceLine
                {
                    ProductTypeSnapshot = "MERCHANDISE",
                    Quantity = totalQty,
                    UnitPrice = unitPrice,
                    LineDiscount = Math.Abs(discount),
                    LineTotal = totalAmount,
                });
            }

            // Unmatched lines stay unlinked for the later merch-link-fix pass.
            if (!string.IsNullOrWhiteSpace(product?.Id))
            {
                foreach (var line in lines) line.ProductId = product.Id;
            }

            seq++;
            var invoiceNumber = $"SP-MERCH-{issueDate:yyMMdd}-{seq:D4}";
            var totalGross = lines.Sum(l => l.UnitPrice * l.Quantity);

            var paymentMethod = MapPaymentMethod((row.payment_method ?? "").Trim());

            var invoice = new Invoice
            {
                InvoiceNumber = invoiceNumber,
                IssueDate = issueDate,
                Lines = lines,
                TotalGross = totalGross,
                TotalDiscount = Math.Abs(discount),
                TotalTax = 0,
                TotalNet = totalAmount,
                Status = "PAID",
            };
            if (!string.IsNullOrWhiteSpace(clientId)) invoice.ClientId = clientId;

            if (!commit)
            {
                report.Created++;
                continue;
            }

            await billing.InsertInvoiceAsync(invoice, ct);

            var payment = new Payment
            {
                InvoiceId = invoice.Id!,
                PaymentDate = issueDate,
                AmountPaid = totalAmount,
                PaymentMethod = paymentMethod,
                LoggedByUserId = adminUser.Id!,
            };
            await payments.InsertPaymentAsync(payment, ct);

            await tracker.RecordAsync(
                InvoiceCollectionName,
                externalKey,
                invoice.Id!,
                notes: $"Merch receipt #{receiptId}, {productName}, net={totalAmount:N0} VND",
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
            "CARD" => "CARD",
            "BANK_TRANSFER" or "BANK" => "BANK_TRANSFER",
            "STRIPE" => "STRIPE",
            _ => "CASH",
        };
    }

    private static DateTime? ParseFlexibleDate(string raw)
    {
        string[] formats = { "yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy", "MM-dd-yyyy", "M-dd-yyyy" };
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
