using SoulPilates.Modules.Payroll.Contracts;

namespace SoulPilates.Modules.Payroll.Application;

/// <summary>
/// Pure functions over <see cref="Partner"/> + <see cref="InvoiceLine"/> that
/// resolve referee commission rates and amounts. Lives outside the
/// <see cref="InvoiceService"/> so it can be unit-tested without a Mongo
/// fixture (mirrors <c>PayrollService.ResolvePrivateCommissionRate</c>).
/// </summary>
internal static class RefereeCommissionCalculator
{
    /// <summary>
    /// Resolves the partner's commission rate for a single invoice line based
    /// on the line's quantity. Picks the **highest** matching rung where
    /// <c>MinPackagesQty ≤ quantity</c>; returns <c>0m</c> when no rung matches
    /// (quantity below the lowest tier, or partner has no tiers configured).
    /// </summary>
    public static decimal ResolveRate(Partner partner, int quantity)
    {
        if (partner.CommissionTiers == null || partner.CommissionTiers.Count == 0)
            return 0m;

        // Highest MinPackagesQty wins among the tiers that qualify.
        decimal? best = null;
        var bestMin = -1;
        foreach (var tier in partner.CommissionTiers)
        {
            if (tier.MinPackagesQty <= quantity && tier.MinPackagesQty > bestMin)
            {
                best = tier.CommissionPercentage;
                bestMin = tier.MinPackagesQty;
            }
        }
        return best ?? 0m;
    }

    /// <summary>
    /// Returns true if the given product type participates in this partner's
    /// referee commission. Case-insensitive, whitespace-tolerant — admin-form
    /// input is forgiving, but storage is canonicalised at write time.
    /// </summary>
    public static bool IsEligible(Partner partner, string? productType)
    {
        if (string.IsNullOrWhiteSpace(productType)) return false;
        if (partner.EligibleProductTypes == null || partner.EligibleProductTypes.Count == 0)
            return false;
        var canonical = productType.Trim();
        foreach (var t in partner.EligibleProductTypes)
        {
            if (string.IsNullOrWhiteSpace(t)) continue;
            if (string.Equals(t.Trim(), canonical, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Sums commission across all eligible lines on an invoice. Each line's
    /// commission = <c>line.LineTotal × ResolveRate(partner, line.Quantity)</c>.
    /// Lines whose product type isn't eligible (or whose product can't be
    /// resolved) contribute zero.
    /// </summary>
    /// <param name="lineTypes">Map of <c>ProductId → product Type</c>. Lines whose product is missing from the map are skipped.</param>
    public static decimal ComputeInvoiceCommission(
        Partner partner,
        IEnumerable<InvoiceLine> lines,
        IReadOnlyDictionary<string, string?> lineTypes)
    {
        decimal total = 0m;
        foreach (var line in lines)
        {
            if (line.ProductId is null) continue;
            if (!lineTypes.TryGetValue(line.ProductId, out var type)) continue;
            if (!IsEligible(partner, type)) continue;
            var rate = ResolveRate(partner, line.Quantity);
            if (rate <= 0m) continue;
            total += line.LineTotal * rate;
        }
        return total;
    }

    /// <summary>
    /// Same calculation as <see cref="ComputeInvoiceCommission"/> but returns a
    /// per-line breakdown alongside the total. The breakdown is used by
    /// <see cref="RefereePayout.LineBreakdown"/> so the partner statement can
    /// be rendered without re-computing rates (or risking drift if the
    /// underlying tier ladder is later edited).
    /// </summary>
    /// <param name="productNames">Optional map of <c>ProductId → display name</c>;
    /// missing entries fall back to the product id as a stable identifier.</param>
    public static (decimal Total, List<RefereePayoutLine> Breakdown) ComputeInvoiceCommissionWithBreakdown(
        Partner partner,
        IEnumerable<InvoiceLine> lines,
        IReadOnlyDictionary<string, string?> lineTypes,
        IReadOnlyDictionary<string, string>? productNames = null)
    {
        decimal total = 0m;
        var breakdown = new List<RefereePayoutLine>();
        foreach (var line in lines)
        {
            if (line.ProductId is null) continue;
            if (!lineTypes.TryGetValue(line.ProductId, out var type)) continue;
            if (!IsEligible(partner, type)) continue;
            var rate = ResolveRate(partner, line.Quantity);
            if (rate <= 0m) continue;

            var commission = line.LineTotal * rate;
            total += commission;
            breakdown.Add(new RefereePayoutLine
            {
                ProductId = line.ProductId,
                ProductDescriptionSnapshot = productNames is not null
                    && productNames.TryGetValue(line.ProductId, out var name)
                        ? name
                        : string.Empty,
                ProductTypeSnapshot = line.ProductTypeSnapshot ?? type,
                Quantity = line.Quantity,
                LineTotal = line.LineTotal,
                RateApplied = rate,
                Commission = commission,
            });
        }
        return (total, breakdown);
    }
}
