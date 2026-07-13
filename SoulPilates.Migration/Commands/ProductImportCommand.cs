using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CsvHelper;
using CsvHelper.Configuration;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Csv;
using SoulPilates.Migration.Reporting;

// Exposes the static MapSheetType / ParseFreelanceTiers helpers (marked internal in P3-S13)
// to the test project. The command itself stays internal.
[assembly: InternalsVisibleTo("SoulPilates.Tests")]

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Imports the studio's <c>Products</c> sheet into the <see cref="Product"/>
/// collection. Idempotent on re-run via the <see cref="IMigrationImportTracker"/>
/// keyed by <c>product:sheet:{name}-{sheet_type}</c> (lowercased, deduped).
///
/// V2 type discrimination:
///   Package           -> PACKAGE
///   Merchandise       -> MERCHANDISE
///   Class / Private / Rental / Freelance / FreelancePackage -> SKIPPED
///     (class pricing now lives on ClassBlueprint; freelance scheduling
///      runs through the blueprint IsFreelance flag + CalendarSession).
///
/// The optional <c>freelance_tiers</c> CSV column is still parsed by
/// <see cref="ParseFreelanceTiers"/> for migration data fidelity, but the
/// resulting HeadcountTier list is no longer written to any entity field.
/// </summary>
internal sealed class ProductImportCommand : IMigrationCommand
{
    private const string CollectionName = "Products";
    private const string ExternalKeyPrefix = "product:sheet:";

    private const int DefaultValidityDays = 90;
    private const int DefaultMaxFreezeDays = 14;

    /// <summary>
    /// Custom corporate package handled per SOW: ONE TECH STOP \u2192 60 credits @ 12,888,888 VND.
    /// Match is case-insensitive on a trimmed product name. The CSV's <c>credits</c> /
    /// <c>default_unit_price</c> still take precedence if non-empty, so a future
    /// renegotiation can be applied via the sheet without a code change.
    /// </summary>
    private const string OneTechStopName = "ONE TECH STOP";
    private const int OneTechStopCredits = 60;
    private const decimal OneTechStopPrice = 12_888_888m;

    private readonly IMongoCollection<Product> _products;
    private readonly IMongoCollection<MerchandiseSku> _skus;
    private readonly IMigrationImportTracker _tracker;

    public ProductImportCommand(MongoDbContext db, IMigrationImportTracker tracker)
    {
        _products = db.GetCollection<Product>(CollectionName);
        _skus = db.GetCollection<MerchandiseSku>("MerchandiseSkus");
        _tracker = tracker;
    }

    public string Name => "products";

    public string Description => "Import the sheet's Products tab.";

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
            HeaderValidated = null,
        };

        List<ProductCsvRow> rows;
        try
        {
            using var reader = new StreamReader(csvPath);
            using var csv = new CsvReader(reader, csvConfig);
            rows = csv.GetRecords<ProductCsvRow>().ToList();
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                $"Failed to parse CSV ({ex.GetType().Name}): {ex.Message}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        // De-dupe across the *current* batch as well as the persistent tracker.
        // Two CSV rows with the same (name, sheet_type) collapse to one product
        // row plus an Info issue, so the receptionist isn't surprised by a
        // silent UNIQUE-violation later.
        var seenInBatch = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = rows[i];
            var rowNum = i + 1;

            var name = (row.product_name ?? string.Empty).Trim();
            var sheetType = (row.sheet_type ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(name))
            {
                report.AddIssue(rowNum, "product_name", MigrationIssueSeverity.Error,
                    "Missing product_name; row rejected.");
                continue;
            }

            // 1) Resolve the sheet type to (Type, FormatRestrictionOverride, Skip).
            var (mappedType, formatOverride, skip, skipReason) = MapSheetType(sheetType);
            if (skip)
            {
                report.AddIssue(rowNum, "sheet_type", MigrationIssueSeverity.Info,
                    skipReason ?? $"sheet_type '{sheetType}' is intentionally skipped.");
                report.Skipped++;
                continue;
            }
            if (mappedType == null)
            {
                report.AddIssue(rowNum, "sheet_type", MigrationIssueSeverity.Error,
                    $"Unknown sheet_type '{sheetType}'; row rejected.");
                continue;
            }

            // 2) Form the idempotency key off the (name, sheet_type) pair, lowercased.
            var key = ExternalKeyPrefix + (name + "-" + sheetType).ToLowerInvariant();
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

            // 3) Populate the entity.
            var product = new Product
            {
                Name = name,
                Type = mappedType!,
                FormatRestriction = formatOverride ?? MapFormatRestriction(row.format_restriction),
                BasePrice = ParseDecimalLoose(row.default_unit_price),
                TaxRate = ParseDecimalLoose(row.tax_rate),
                IsActive = true,
                Credits = DeriveCredits(name, row.credits),
                ValidityDays = ParseIntLoose(row.validity_days, defaultValue: DefaultValidityDays),
                MaxFreezeDays = DefaultMaxFreezeDays,
                StockQuantity = ParseIntLoose(row.stock_quantity),
                Sku = string.IsNullOrWhiteSpace(row.sku) ? null : row.sku!.Trim(),
                Variants = ParseVariants(row.variants),
            };

            // 4) ONE TECH STOP corporate special-case. Apply *after* the normal
            //    parsing so an explicit value in the CSV takes precedence.
            if (string.Equals(name, OneTechStopName, StringComparison.OrdinalIgnoreCase))
            {
                if (product.Credits == 0) product.Credits = OneTechStopCredits;
                if (product.BasePrice == 0) product.BasePrice = OneTechStopPrice;
                product.Type = "PACKAGE";
                if (product.ValidityDays == DefaultValidityDays && string.IsNullOrWhiteSpace(row.validity_days))
                {
                    // Corporate clients don't have an aggressive expiry; bump to a year.
                    product.ValidityDays = 365;
                }
                report.AddIssue(rowNum, null, MigrationIssueSeverity.Info,
                    "Custom corporate package detected (ONE TECH STOP) \u2014 backfilled credits=60, price=12,888,888.");
            }

            if (!commit)
            {
                report.Created++;
                continue;
            }

            await _products.InsertOneAsync(product, cancellationToken: ct);
            await _tracker.RecordAsync(
                CollectionName,
                key,
                product.Id!,
                notes: $"Imported '{name}' ({mappedType}); price={product.BasePrice}",
                ct);

            // P3-S14: for MERCHANDISE rows, fan the flat Variants list out into
            // individual MerchandiseSku rows so per-variant stock is tracked
            // from day one. Idempotency-by-product: skip if any SKU already
            // exists for this product id (subsequent imports won't double-insert).
            if (product.Type == "MERCHANDISE" && product.Variants.Count > 0)
            {
                var existing = await _skus
                    .Find(s => s.ProductId == product.Id!)
                    .AnyAsync(ct);
                if (!existing)
                {
                    var split = SplitStockAcrossVariants(product.StockQuantity, product.Variants);
                    foreach (var (variantLabel, stock) in split)
                    {
                        var (color, size) = ParseVariantLabel(variantLabel);
                        await _skus.InsertOneAsync(new MerchandiseSku
                        {
                            ProductId = product.Id!,
                            VariantColor = color,
                            VariantSize = size,
                            StockQuantity = stock,
                            ReorderThreshold = 0,
                        }, cancellationToken: ct);
                    }
                }
            }

            report.Created++;
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    // -----------------------------------------------------------------
    // Mapping helpers
    // -----------------------------------------------------------------

    /// <summary>
    /// Maps the sheet's free-form <c>sheet_type</c> label to the entity's
    /// canonical Type string. Returns:
    ///   - mappedType: the entity's <c>Type</c> ("PACKAGE", "MERCHANDISE"); null on unknown.
    ///   - formatOverride: forces <see cref="Product.FormatRestriction"/> regardless of the
    ///     sheet's format_restriction column (used for "Private" → PACKAGE+PRIVATE).
    ///   - skip: true if this row should be intentionally skipped.
    ///   - skipReason: human-readable reason if <c>skip</c> is true.
    ///
    /// V2: class/private/rental/freelance sheet types are now skipped because
    /// class pricing lives on ClassBlueprint.DropInPrice and freelance scheduling
    /// runs through the blueprint's IsFreelance flag.
    /// </summary>
    internal static (string? mappedType, string? formatOverride, bool skip, string? skipReason) MapSheetType(string raw)
    {
        var key = (raw ?? string.Empty).Trim().ToLowerInvariant();
        return key switch
        {
            "class" => (null, null, true, "V2: class pricing now lives on ClassBlueprint — skipped."),
            "private" => (null, null, true, "V2: private class pricing now lives on ClassBlueprint — skipped."),
            "rental" => (null, null, true, "V2: rental product type deprecated — skipped."),
            "freelance" or "freelance1" => (null, null, true, "V2: freelance pricing now lives on ClassBlueprint — skipped."),
            "freelance package" or "freelance_package" or "freelancepackage" =>
                (null, null, true, "V2: freelance package type deprecated — skipped."),
            "package" => ("PACKAGE", null, false, null),
            "merchandise" => ("MERCHANDISE", null, false, null),
            _ => (null, null, false, null),
        };
    }

    /// <summary>Maps the sheet's free-form format-restriction label to the entity enum string.</summary>
    private static string MapFormatRestriction(string? raw)
    {
        var key = (raw ?? string.Empty).Trim().ToLowerInvariant();
        return key switch
        {
            "group" => "GROUP",
            "private" => "PRIVATE",
            "mixed" => "MIXED",
            "none" or "" => "NONE",
            _ => "NONE",
        };
    }

    /// <summary>Splits semicolon-delimited variants, trimming and dropping empties. Returns empty list on null/empty input.</summary>
    private static List<string> ParseVariants(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
        return raw
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToList();
    }

    /// <summary>
    /// P3-S14: Splits an existing flat <see cref="Product.StockQuantity"/> evenly across the
    /// product's <c>Variants</c> labels (Q3-S14-3=A). Any remainder lands on the first variant
    /// so the total reconciles exactly. Returns <c>(variantLabel, stock)</c> pairs ready for
    /// SKU insertion.
    /// </summary>
    /// <example>30 across ["Black", "Navy", "White"] → [(Black, 10), (Navy, 10), (White, 10)].</example>
    /// <example>31 across the same → [(Black, 11), (Navy, 10), (White, 10)].</example>
    public static List<(string Variant, int Stock)> SplitStockAcrossVariants(int totalStock, List<string> variants)
    {
        if (variants is null || variants.Count == 0) return new List<(string, int)>();
        if (totalStock < 0) totalStock = 0;

        var n = variants.Count;
        var basePer = totalStock / n;
        var remainder = totalStock % n;

        var result = new List<(string Variant, int Stock)>(n);
        for (var i = 0; i < n; i++)
        {
            var stock = basePer + (i == 0 ? remainder : 0);
            result.Add((variants[i], stock));
        }
        return result;
    }

    /// <summary>
    /// P3-S14: Splits a free-form variant label into (Color, Size) parts. The studio uses both
    /// flat colour names ("Black") and slashed colour/size pairs ("Black/M"). Anything after
    /// the first slash becomes the size; the whole string is the colour if no slash is present.
    /// </summary>
    internal static (string? Color, string? Size) ParseVariantLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return (null, null);
        var trimmed = label.Trim();
        var slash = trimmed.IndexOf('/');
        if (slash < 0) return (trimmed, null);
        var color = trimmed.Substring(0, slash).Trim();
        var size = trimmed.Substring(slash + 1).Trim();
        return (string.IsNullOrEmpty(color) ? null : color, string.IsNullOrEmpty(size) ? null : size);
    }

    /// <summary>
    /// Parses the sheet's <c>freelance_tiers</c> column — a semicolon-separated list of
    /// <c>headcount:price</c> pairs. Pairs are normalised, deduplicated on headcount
    /// (last write wins), and sorted ascending. Malformed pairs are silently skipped.
    /// Returns an empty list on null/empty input.
    ///
    /// V2: This parser is retained for data validation but its output is no longer
    /// written to any Product field (HeadcountPricingTiers was removed).
    /// </summary>
    /// <example><c>"1:250000;3:200000;6:190000"</c> → [(1, 250000), (3, 200000), (6, 190000)]</example>
    internal static List<FreelanceTier> ParseFreelanceTiers(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new List<FreelanceTier>();

        var byHeadcount = new Dictionary<int, decimal>();
        var pairs = raw.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var pair in pairs)
        {
            var sep = pair.IndexOf(':');
            if (sep <= 0 || sep == pair.Length - 1) continue;
            var hcText = pair.Substring(0, sep).Trim();
            var priceText = pair.Substring(sep + 1).Trim();
            var hc = ParseIntLoose(hcText, defaultValue: 0);
            var price = ParseDecimalLoose(priceText);
            if (hc <= 0 || price <= 0m) continue;
            byHeadcount[hc] = price; // last write wins on duplicate headcount
        }

        return byHeadcount
            .OrderBy(kv => kv.Key)
            .Select(kv => new FreelanceTier { Headcount = kv.Key, Price = kv.Value })
            .ToList();
    }

    /// <summary>
    /// Migration-local tier type. Replaces the removed Product.HeadcountTier.
    /// Used only by <see cref="ParseFreelanceTiers"/> for CSV validation.
    /// </summary>
    internal class FreelanceTier
    {
        public int Headcount { get; set; }
        public decimal Price { get; set; }
    }

    /// <summary>
    /// Derives credit count: first tries the explicit CSV column, then falls back
    /// to parsing the leading number from the product name (e.g. "10 Group Class Pack" → 10,
    /// "Single Group Class" → 1). This fixes the missing-credits-column issue.
    /// </summary>
    private static int DeriveCredits(string name, string? csvCredits)
    {
        var explicit_ = ParseIntLoose(csvCredits);
        if (explicit_ > 0) return explicit_;

        // Derive from name prefix: "5 Group Class Pack" → 5
        var m = Regex.Match(name, @"^(\d+)\s");
        if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > 0)
            return n;

        // "Single ..." variants → 1 credit
        if (name.StartsWith("Single", StringComparison.OrdinalIgnoreCase))
            return 1;

        // "Duo ..." → 1 (one session, 2 people)
        if (name.StartsWith("Duo", StringComparison.OrdinalIgnoreCase))
            return 1;

        return 0; // MERCHANDISE or truly unknown
    }

    private static decimal ParseDecimalLoose(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0m;
        var stripped = new string(raw.Where(c => char.IsDigit(c) || c == '.' || c == '-').ToArray());
        return decimal.TryParse(stripped, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0m;
    }

    private static int ParseIntLoose(string? raw, int defaultValue = 0)
    {
        if (string.IsNullOrWhiteSpace(raw)) return defaultValue;
        var stripped = new string(raw.Where(c => char.IsDigit(c) || c == '-').ToArray());
        return int.TryParse(stripped, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : defaultValue;
    }
}
