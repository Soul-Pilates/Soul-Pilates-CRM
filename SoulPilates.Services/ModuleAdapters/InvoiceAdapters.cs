using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Services.Documents;

namespace SoulPilates.Services;

internal sealed class ReceiptRenderer(IDocumentRenderer renderer) : IReceiptRenderer
{
    public byte[] Render(InvoiceReceiptModel model) => renderer.Render(new InvoiceReceiptDocument(), model);
}

internal sealed class InvoiceReferrals : IInvoiceReferrals
{
    private readonly IMongoCollection<Partner> _partners;
    private readonly IMongoCollection<RefereePayout> _refereePayouts;
    private readonly IProductService _products;

    public InvoiceReferrals(IMongoDatabase db, IProductService products)
    {
        _partners = db.GetCollection<Partner>("Partners");
        _refereePayouts = db.GetCollection<RefereePayout>("RefereePayouts");
        _products = products;
        // P2-S10: unique (InvoiceId, PartnerId) so re-firing payment on the same
        // invoice replaces rather than duplicates the payout row.
        var keys = Builders<RefereePayout>.IndexKeys
            .Ascending(r => r.InvoiceId)
            .Ascending(r => r.PartnerId);
        _refereePayouts.Indexes.CreateOne(new CreateIndexModel<RefereePayout>(keys,
            new CreateIndexOptions { Unique = true, Name = "ux_invoice_partner" }));
    }

    /// <summary>
    /// P2-S10. If the invoice carries a <c>RefereePartnerId</c>, compute the
    /// commission across eligible lines and upsert a single
    /// <see cref="RefereePayout"/> row keyed on <c>(InvoiceId, PartnerId)</c>.
    /// Zero-amount results delete any prior row (e.g. eligibility was rolled
    /// back on the partner since the last payment).
    /// </summary>
    public async Task UpsertAsync(Invoice invoice)
    {
        if (string.IsNullOrWhiteSpace(invoice.RefereePartnerId)) return;

        var partner = await _partners.Find(p => p.Id == invoice.RefereePartnerId).FirstOrDefaultAsync();
        if (partner is null) return;

        // Resolve product types AND display names in one round-trip. The names
        // feed the per-line breakdown snapshot so the partner statement is
        // self-describing without re-joining Products later.
        var productIds = invoice.Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
            .Select(l => l.ProductId!)
            .Distinct()
            .ToList();
        var products = productIds.Count == 0
            ? new List<Product>()
            : await _products.ListByIdsAsync(productIds);
        var typeById = products.ToDictionary(p => p.Id!, p => (string?)p.Type);
        var nameById = products.ToDictionary(p => p.Id!, p => p.Name ?? string.Empty);

        var (amount, breakdown) = RefereeCommissionCalculator.ComputeInvoiceCommissionWithBreakdown(
            partner, invoice.Lines, typeById, nameById);

        var existing = await _refereePayouts
            .Find(r => r.InvoiceId == invoice.Id && r.PartnerId == partner.Id)
            .FirstOrDefaultAsync();

        // Eligibility revoked → tear the old row down rather than leave a phantom.
        if (amount <= 0m)
        {
            if (existing is not null)
                await _refereePayouts.DeleteOneAsync(r => r.Id == existing.Id);
            return;
        }

        var row = new RefereePayout
        {
            Id = existing?.Id,
            PartnerId = partner.Id!,
            InvoiceId = invoice.Id!,
            InvoiceNumber = invoice.InvoiceNumber,
            Amount = amount,
            Year = invoice.IssueDate.Year,
            Month = invoice.IssueDate.Month,
            // Preserve the admin's mark-paid decision across re-emissions.
            PaidStatus = existing?.PaidStatus ?? "PENDING",
            PaidAt = existing?.PaidAt,
            CreatedAt = existing?.CreatedAt ?? DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,

            // ── Snapshot block (P5 financial-integrity) ──
            // Capture name + tier ladder at emission time. A later edit to the
            // Partner.CommissionTiers (or even a rename) leaves prior payouts
            // untouched: the statement is reconstructible from this row alone.
            PartnerNameSnapshot = partner.BusinessName ?? string.Empty,
            TiersSnapshot = partner.CommissionTiers.Select(t => new PartnerCommissionTier
            {
                MinPackagesQty = t.MinPackagesQty,
                CommissionPercentage = t.CommissionPercentage,
            }).ToList(),
            LineBreakdown = breakdown,
        };

        if (existing is null)
            await _refereePayouts.InsertOneAsync(row);
        else
            await _refereePayouts.ReplaceOneAsync(r => r.Id == existing.Id, row);
    }

}
