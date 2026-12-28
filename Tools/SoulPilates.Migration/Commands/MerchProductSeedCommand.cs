using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Seeds the merchandise <see cref="Product"/> rows and their per-variant
/// <see cref="MerchandiseSku"/> rows. The Products CSV stores merchandise in
/// a side-table (columns 16-19) that the main <see cref="ProductImportCommand"/>
/// doesn't parse, so this command fills the gap.
///
/// Idempotent: skips any product whose name already exists with Type = MERCHANDISE.
/// </summary>
internal sealed class MerchProductSeedCommand(ICatalogImport catalog) : IMigrationCommand
{
    public string Name => "merch-products";

    public string Description => "Seed merchandise products + SKU variants from the Products sheet side-table.";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        // ── Merchandise definitions from Products CSV side-table ──────
        // Extracted from columns 16-19 of the exported sheet.
        var merchDefs = new[]
        {
            new MerchDef("Grip Socks", 80_000m, new[]
            {
                "blue", "pink", "black", "white", "grey", "brown", "green",
                "purple", "red", "yellow",
            }),
            new MerchDef("Regular Grip Socks", 80_000m, new[]
            {
                "pink", "black", "white", "grey",
            }),
            new MerchDef("Regular Grip Socks 3 Pack", 150_000m, new[]
            {
                "purple", "pink", "black", "white",
            }),
            new MerchDef("Soul Pilates Socks", 250_000m, new[]
            {
                "white", "black", "grey",
            }),
            new MerchDef("Soul Pilates Socks 3 Pack", 400_000m, new[]
            {
                "white", "black", "grey",
            }),
        };

        foreach (var def in merchDefs)
        {
            // Idempotency check
            var exists = await catalog.FindMerchandiseAsync(def.Name, ct);

            if (exists != null)
            {
                Console.WriteLine($"  ⤳ '{def.Name}' already exists; skipped.");
                report.Skipped++;
                continue;
            }

            var product = new Product
            {
                Name = def.Name,
                Type = "MERCHANDISE",
                FormatRestriction = "NONE",
                BasePrice = def.Price,
                TaxRate = 0m,
                IsActive = true,
                Credits = 0,
                ValidityDays = 0,
                MaxFreezeDays = 0,
                StockQuantity = 0,
                Variants = def.Colors.ToList(),
            };

            if (!commit)
            {
                Console.WriteLine($"  [DRY] Would create: {def.Name} ({def.Price:N0} VND, {def.Colors.Length} variants)");
                report.Created++;
                continue;
            }

            await catalog.InsertProductAsync(product, ct);
            Console.WriteLine($"  ✓ Created Product: {def.Name} ({def.Price:N0} VND)");

            // Create per-variant SKU rows
            foreach (var color in def.Colors)
            {
                await catalog.InsertMerchandiseSkuAsync(new MerchandiseSku
                {
                    ProductId = product.Id!,
                    VariantColor = char.ToUpper(color[0]) + color[1..], // Capitalize
                    VariantSize = "One-size",
                    StockQuantity = 0, // Stock not tracked in legacy sheet
                    ReorderThreshold = 0,
                }, ct);
            }
            Console.WriteLine($"    → {def.Colors.Length} SKU variants created");

            report.Created++;
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    private record MerchDef(string Name, decimal Price, string[] Colors);
}
