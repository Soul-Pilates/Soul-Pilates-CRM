using FluentAssertions;
using SoulPilates.Core.Entities;
using SoulPilates.Services;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P2-S10 — pure-function calculator tests. The Mongo-backed orchestration is
/// covered by the existing AccountingService end-to-end fixtures; these tests
/// pin down the math + edge cases without spinning up a database.
/// </summary>
public class RefereeCommissionTests
{
    /// <summary>Spec example: "Monty 5% on 4.75M package invoice → 237.5K".</summary>
    [Fact]
    public void Spec_example_Monty_5pct_on_4_75M_package_yields_237_500()
    {
        var monty = new Partner
        {
            Id = "monty-id",
            BusinessName = "Monty",
            EligibleProductTypes = new() { "PACKAGE" },
            CommissionTiers = new()
            {
                new PartnerCommissionTier { MinPackagesQty = 1, CommissionPercentage = 0.05m },
            },
        };
        var line = new InvoiceLine
        {
            ProductId = "pkg-id",
            Quantity = 1,
            UnitPrice = 4_750_000m,
            LineTotal = 4_750_000m,
        };
        var typeMap = new Dictionary<string, string?> { ["pkg-id"] = "PACKAGE" };

        var commission = RefereeCommissionCalculator.ComputeInvoiceCommission(monty, new[] { line }, typeMap);

        commission.Should().Be(237_500m);
    }

    [Fact]
    public void Tier_resolution_picks_highest_matching_rung()
    {
        var partner = new Partner
        {
            CommissionTiers = new()
            {
                new PartnerCommissionTier { MinPackagesQty = 1,  CommissionPercentage = 0.05m },
                new PartnerCommissionTier { MinPackagesQty = 10, CommissionPercentage = 0.07m },
            },
        };

        RefereeCommissionCalculator.ResolveRate(partner, 0).Should().Be(0m);   // below lowest
        RefereeCommissionCalculator.ResolveRate(partner, 1).Should().Be(0.05m);
        RefereeCommissionCalculator.ResolveRate(partner, 9).Should().Be(0.05m);
        RefereeCommissionCalculator.ResolveRate(partner, 10).Should().Be(0.07m);
        RefereeCommissionCalculator.ResolveRate(partner, 100).Should().Be(0.07m);
    }

    [Fact]
    public void No_tiers_returns_zero_rate()
    {
        var partner = new Partner { CommissionTiers = new() };
        RefereeCommissionCalculator.ResolveRate(partner, 999).Should().Be(0m);
    }

    [Fact]
    public void Eligibility_is_case_insensitive_and_trimmed()
    {
        var partner = new Partner { EligibleProductTypes = new() { " package ", "merchandise" } };
        RefereeCommissionCalculator.IsEligible(partner, "PACKAGE").Should().BeTrue();
        RefereeCommissionCalculator.IsEligible(partner, "Package").Should().BeTrue();
        RefereeCommissionCalculator.IsEligible(partner, "MERCHANDISE").Should().BeTrue();
        RefereeCommissionCalculator.IsEligible(partner, "CLASS").Should().BeFalse();
        RefereeCommissionCalculator.IsEligible(partner, null).Should().BeFalse();
        RefereeCommissionCalculator.IsEligible(partner, "").Should().BeFalse();
    }

    [Fact]
    public void Empty_eligibility_means_zero_commission_everywhere()
    {
        var partner = new Partner
        {
            EligibleProductTypes = new(),
            CommissionTiers = new() { new() { MinPackagesQty = 1, CommissionPercentage = 0.05m } },
        };
        RefereeCommissionCalculator.IsEligible(partner, "PACKAGE").Should().BeFalse();
    }

    [Fact]
    public void Non_eligible_product_types_are_excluded_from_invoice_total()
    {
        var partner = new Partner
        {
            EligibleProductTypes = new() { "PACKAGE" },
            CommissionTiers = new() { new() { MinPackagesQty = 1, CommissionPercentage = 0.10m } },
        };
        var lines = new[]
        {
            new InvoiceLine { ProductId = "pkg",   Quantity = 1, LineTotal = 1_000_000m },
            new InvoiceLine { ProductId = "drop",  Quantity = 1, LineTotal = 500_000m   }, // MERCHANDISE, excluded
            new InvoiceLine { ProductId = "shirt", Quantity = 1, LineTotal = 200_000m   }, // CLASS, excluded
        };
        var typeMap = new Dictionary<string, string?>
        {
            ["pkg"] = "PACKAGE",
            ["drop"] = "MERCHANDISE",
            ["shirt"] = "CLASS",
        };

        RefereeCommissionCalculator.ComputeInvoiceCommission(partner, lines, typeMap)
            .Should().Be(100_000m); // only the package line
    }

    [Fact]
    public void Customised_eligibility_can_include_class_type()
    {
        var partner = new Partner
        {
            EligibleProductTypes = new() { "PACKAGE", "CLASS" },
            CommissionTiers = new() { new() { MinPackagesQty = 1, CommissionPercentage = 0.10m } },
        };
        var lines = new[]
        {
            new InvoiceLine { ProductId = "pkg",  Quantity = 1, LineTotal = 1_000_000m },
            new InvoiceLine { ProductId = "drop", Quantity = 1, LineTotal = 500_000m   },
        };
        var typeMap = new Dictionary<string, string?> { ["pkg"] = "PACKAGE", ["drop"] = "CLASS" };

        RefereeCommissionCalculator.ComputeInvoiceCommission(partner, lines, typeMap)
            .Should().Be(150_000m);
    }

    [Fact]
    public void Tier_at_quantity_9_uses_5pct_not_7pct()
    {
        var partner = new Partner
        {
            EligibleProductTypes = new() { "PACKAGE" },
            CommissionTiers = new()
            {
                new PartnerCommissionTier { MinPackagesQty = 1,  CommissionPercentage = 0.05m },
                new PartnerCommissionTier { MinPackagesQty = 10, CommissionPercentage = 0.07m },
            },
        };
        var line = new InvoiceLine { ProductId = "pkg", Quantity = 9, LineTotal = 900_000m };
        var typeMap = new Dictionary<string, string?> { ["pkg"] = "PACKAGE" };

        RefereeCommissionCalculator.ComputeInvoiceCommission(partner, new[] { line }, typeMap)
            .Should().Be(45_000m); // 9 × 100K × 5%
    }

    [Fact]
    public void Tier_at_quantity_10_promotes_to_7pct()
    {
        var partner = new Partner
        {
            EligibleProductTypes = new() { "PACKAGE" },
            CommissionTiers = new()
            {
                new PartnerCommissionTier { MinPackagesQty = 1,  CommissionPercentage = 0.05m },
                new PartnerCommissionTier { MinPackagesQty = 10, CommissionPercentage = 0.07m },
            },
        };
        var line = new InvoiceLine { ProductId = "pkg", Quantity = 10, LineTotal = 1_000_000m };
        var typeMap = new Dictionary<string, string?> { ["pkg"] = "PACKAGE" };

        RefereeCommissionCalculator.ComputeInvoiceCommission(partner, new[] { line }, typeMap)
            .Should().Be(70_000m); // 10 × 100K × 7%
    }

    [Fact]
    public void Lines_with_unresolved_product_type_are_skipped()
    {
        var partner = new Partner
        {
            EligibleProductTypes = new() { "PACKAGE" },
            CommissionTiers = new() { new() { MinPackagesQty = 1, CommissionPercentage = 0.10m } },
        };
        var lines = new[]
        {
            new InvoiceLine { ProductId = "pkg",     Quantity = 1, LineTotal = 1_000_000m },
            new InvoiceLine { ProductId = "missing", Quantity = 1, LineTotal = 500_000m   },
        };
        // typeMap has no entry for "missing" — line silently contributes zero.
        var typeMap = new Dictionary<string, string?> { ["pkg"] = "PACKAGE" };

        RefereeCommissionCalculator.ComputeInvoiceCommission(partner, lines, typeMap)
            .Should().Be(100_000m);
    }

    [Fact]
    public void Multiple_eligible_lines_sum_independently_per_tier()
    {
        // Each line is evaluated against its own quantity — a 9-pack and a
        // 10-pack on the same invoice produce 5% and 7% respectively.
        var partner = new Partner
        {
            EligibleProductTypes = new() { "PACKAGE" },
            CommissionTiers = new()
            {
                new PartnerCommissionTier { MinPackagesQty = 1,  CommissionPercentage = 0.05m },
                new PartnerCommissionTier { MinPackagesQty = 10, CommissionPercentage = 0.07m },
            },
        };
        var lines = new[]
        {
            new InvoiceLine { ProductId = "pkg9",  Quantity = 9,  LineTotal = 900_000m   },
            new InvoiceLine { ProductId = "pkg10", Quantity = 10, LineTotal = 1_000_000m },
        };
        var typeMap = new Dictionary<string, string?>
        {
            ["pkg9"] = "PACKAGE",
            ["pkg10"] = "PACKAGE",
        };

        RefereeCommissionCalculator.ComputeInvoiceCommission(partner, lines, typeMap)
            .Should().Be(45_000m + 70_000m); // 115_000
    }
}
