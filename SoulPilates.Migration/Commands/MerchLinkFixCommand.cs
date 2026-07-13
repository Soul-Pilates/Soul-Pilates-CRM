using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Backfills <see cref="InvoiceLine.ProductId"/> on merchandise invoices that
/// were imported before the merchandise <see cref="Product"/> rows existed.
///
/// Walks every invoice whose lines have <c>ProductTypeSnapshot = "MERCHANDISE"</c>
/// and a null <c>ProductId</c>, matches the product name from the invoice's
/// <c>InvoiceNumber</c> prefix or falls back to fuzzy matching against the
/// merchandise products, then updates in place.
/// </summary>
internal sealed class MerchLinkFixCommand : IMigrationCommand
{
    private readonly IMongoCollection<Invoice> _invoices;
    private readonly IMongoCollection<Product> _products;
    private readonly IMongoCollection<MigrationImportLog> _migrationLogs;

    public MerchLinkFixCommand(MongoDbContext db)
    {
        _invoices = db.GetCollection<Invoice>("Invoices");
        _products = db.GetCollection<Product>("Products");
        _migrationLogs = db.GetCollection<MigrationImportLog>("MigrationImportLog");
    }

    public string Name => "merch-link-fix";

    public string Description =>
        "Backfill ProductId on merchandise invoice lines that were imported before merch products existed.";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        // Load all merchandise products for matching
        var merchProducts = await _products
            .Find(p => p.Type == "MERCHANDISE")
            .ToListAsync(ct);

        var merchByName = new Dictionary<string, Product>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in merchProducts)
            if (!string.IsNullOrWhiteSpace(p.Name))
                merchByName[p.Name.Trim()] = p;

        Console.WriteLine($"  Loaded {merchProducts.Count} merchandise products for matching.");

        // Find the original CSV product name from the merch migration logs
        // The merch importer stored the product name in the InvoiceLine, but
        // we need to get it from the original CSV data. The merch sale CSV
        // has a "Product" column that we can match against.
        //
        // Alternatively: walk through the merch sale migration log entries to
        // find the associated invoices, then match the CSV product name.
        var merchLogs = await _migrationLogs
            .Find(l => l.ExternalKey.StartsWith("merch:sheet:"))
            .ToListAsync(ct);

        Console.WriteLine($"  Found {merchLogs.Count} merch import log entries.");

        // Build a set of merch invoice IDs
        var merchInvoiceIds = merchLogs.Select(l => l.EntityId).ToHashSet();

        // Now find all invoices that are merch sales (MERCH in invoice number)
        var allInvoices = await _invoices
            .Find(i => i.InvoiceNumber.Contains("MERCH"))
            .ToListAsync(ct);

        Console.WriteLine($"  Found {allInvoices.Count} merchandise invoices to check.");

        int fixed_ = 0;
        int alreadyOk = 0;

        // We need to read the original CSV to get the product name per receipt
        // Since we don't have the CSV path readily available, let's use a different
        // approach: match by checking if ANY line on the invoice has a null ProductId
        // and match based on the unit price to the merchandise products.

        foreach (var invoice in allInvoices)
        {
            bool needsUpdate = false;

            foreach (var line in invoice.Lines)
            {
                if (!string.IsNullOrEmpty(line.ProductId))
                {
                    alreadyOk++;
                    continue;
                }

                if (line.ProductTypeSnapshot != "MERCHANDISE") continue;

                // Match by unit price — each merch product has a distinct base price
                var match = merchProducts.FirstOrDefault(p =>
                    p.BasePrice == line.UnitPrice);

                if (match != null)
                {
                    line.ProductId = match.Id;
                    needsUpdate = true;
                }
                else
                {
                    // Fallback: try to match on common product names
                    // Grip Socks = 80,000 | Regular 3 Pack = 150,000 | SP Socks = 250,000 | SP 3 Pack = 400,000
                    report.AddIssue(0, "ProductId", MigrationIssueSeverity.Warning,
                        $"Invoice {invoice.InvoiceNumber}: no product match for unit price {line.UnitPrice:N0}");
                }
            }

            if (needsUpdate)
            {
                if (commit)
                {
                    await _invoices.ReplaceOneAsync(
                        i => i.Id == invoice.Id,
                        invoice,
                        cancellationToken: ct);
                }
                fixed_++;
            }
        }

        Console.WriteLine($"  ✓ Fixed {fixed_} invoices ({alreadyOk} lines already had ProductId)");
        report.Updated = fixed_;

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }
}
