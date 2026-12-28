using MongoDB.Bson;
using System.Text.RegularExpressions;
using SoulPilates.SharedKernel;
using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Exceptions;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services.Documents;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace SoulPilates.Services;

public class InvoiceService : IInvoiceService
{
    private readonly MongoDbContext _db;
    private readonly IMongoCollection<Invoice> _invoices;
    private readonly IMongoCollection<Payment> _payments;
    private readonly IMongoCollection<ClientPackage> _clientPackages;
    private readonly IMongoCollection<Product> _products;
    private readonly IMongoCollection<Client> _clients;
    private readonly IMongoCollection<Partner> _partners;
    private readonly IMongoCollection<RefereePayout> _refereePayouts;
    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IDocumentRenderer _documentRenderer;
    private readonly IEmailService _emailService;
    private readonly IMerchandiseSkuService _skuService;
    private readonly IAuditLogger _audit;

    public InvoiceService(MongoDbContext dbContext, IDocumentRenderer documentRenderer, IEmailService emailService, IMerchandiseSkuService skuService, IAuditLogger audit)
    {
        _db = dbContext;
        _invoices = dbContext.GetCollection<Invoice>("Invoices");
        _payments = dbContext.GetCollection<Payment>("Payments");
        _clientPackages = dbContext.GetCollection<ClientPackage>("ClientPackages");
        _products = dbContext.GetCollection<Product>("Products");
        _clients = dbContext.GetCollection<Client>("Clients");
        _partners = dbContext.GetCollection<Partner>("Partners");
        _refereePayouts = dbContext.GetCollection<RefereePayout>("RefereePayouts");
        _attendances = dbContext.GetCollection<Attendance>("Attendances");
        _documentRenderer = documentRenderer;
        _emailService = emailService;
        _skuService = skuService;
        _audit = audit;

        InvoiceNumbers.EnsureIndex(_invoices);

        // P2-S10: unique (InvoiceId, PartnerId) so re-firing payment on the same
        // invoice replaces rather than duplicates the payout row.
        var keys = Builders<RefereePayout>.IndexKeys
            .Ascending(r => r.InvoiceId)
            .Ascending(r => r.PartnerId);
        _refereePayouts.Indexes.CreateOne(new CreateIndexModel<RefereePayout>(keys,
            new CreateIndexOptions { Unique = true, Name = "ux_invoice_partner" }));
    }

    public async Task<Invoice> CreateInvoiceAsync(Invoice invoice)
    {
        var linked = invoice.Lines.Select(l => l.AttendanceId).OfType<string>().ToList();
        if (linked.Count > 0 && invoice.PaymentMethod is not ("SEPAY" or "PAYOS" or "STRIPE") &&
            await _attendances.Find(a => linked.Contains(a.Id!) && (a.Status == "RESERVED" ||
                a.PaymentMethod == "SEPAY_DEPOSIT" || a.PaymentMethod == "PAYOS_DEPOSIT" || a.PaymentMethod == "STRIPE_DEPOSIT" ||
                a.PaymentMethod == "SEPAY_FULL" || a.PaymentMethod == "PAYOS_FULL" || a.PaymentMethod == "STRIPE_FULL")).AnyAsync())
            throw new InvalidOperationException("PAYMENT.USE_BALANCE_CHECKOUT");
        // Snapshot Product.Type onto each line BEFORE persisting. This is the
        // P5 financial-integrity fix: a later reclassification of a product
        // (e.g. moving it from PACKAGE → MERCHANDISE) must not retroactively
        // change MonthlyWashout.RevenueByCategory for the month this invoice
        // was issued in. We resolve all product ids in one round-trip.
        var productIdsForSnapshot = invoice.Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
            .Select(l => l.ProductId!)
            .Distinct()
            .ToList();
        var snapshotTypeById = productIdsForSnapshot.Count == 0
            ? new Dictionary<string, string?>()
            : (await _products.Find(p => productIdsForSnapshot.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id!, p => (string?)p.Type);

        // Populate per-line LineTotal so downstream consumers (receipt, reports)
        // don't need to re-derive it. Honours an explicitly-supplied LineDiscount.
        foreach (var line in invoice.Lines)
        {
            line.Id ??= MongoDB.Bson.ObjectId.GenerateNewId().ToString();
            if (line.LineTotal == 0)
                line.LineTotal = (line.UnitPrice * line.Quantity) - line.LineDiscount;

            // Only set the snapshot if the caller didn't already populate it
            // (e.g. a migration importer reconstructing historical invoices).
            if (string.IsNullOrWhiteSpace(line.ProductTypeSnapshot)
                && !string.IsNullOrWhiteSpace(line.ProductId)
                && snapshotTypeById.TryGetValue(line.ProductId!, out var snapType))
            {
                line.ProductTypeSnapshot = snapType;
            }
        }

        invoice.TotalGross = invoice.Lines.Sum(l => l.UnitPrice * l.Quantity);
        invoice.TotalNet = invoice.TotalGross - invoice.TotalDiscount + invoice.TotalTax + invoice.OnlineFeeAmount;
        invoice.Status = "UNPAID";

        // The check-in worker and POS may both have observed no invoice yet.
        // Acquire locks in a fixed order even for an invoice covering multiple bookings.
        var gates = new List<PaymentLock>();
        try
        {
            foreach (var id in linked.Distinct().Order(StringComparer.Ordinal))
                gates.Add(await PaymentLock.TakeAsync(_db, "invoice-attendance:" + id));
            if (linked.Count > 0 && await _invoices.Find(i => i.Status != "VOIDED" &&
                    i.Lines.Any(l => l.AttendanceId != null && linked.Contains(l.AttendanceId))).AnyAsync())
                throw new InvalidOperationException("INVOICE.BOOKING_ALREADY_INVOICED");

            if (string.IsNullOrWhiteSpace(invoice.InvoiceNumber))
            {
                var numbers = new InvoiceNumbers(_db);
                var reserved = invoice.PaymentMethod == "SEPAY" && invoice.Id != null
                    ? await numbers.ReservedAsync(invoice.Id) : null;
                invoice.InvoiceNumber = reserved ?? await numbers.NextAsync(invoice.IssueDate);
            }
            await _invoices.InsertOneAsync(invoice);
        }
        finally
        {
            foreach (var gate in gates) await gate.DisposeAsync();
        }

        // P4-S04 — audit the new invoice. EntityLabel = the human-readable number
        // so the timeline reads "created INV-260511-0001" rather than an ObjectId.
        await _audit.LogAsync(
            action: "CREATE",
            entityType: "Invoice",
            entityId: invoice.Id!,
            entityLabel: invoice.InvoiceNumber,
            after: new
            {
                invoice.ClientId,
                invoice.InvoiceNumber,
                invoice.IssueDate,
                invoice.TotalGross,
                invoice.TotalDiscount,
                invoice.TotalTax,
                invoice.TotalNet,
                invoice.Status,
                LineCount = invoice.Lines?.Count ?? 0,
            });

        // Zero-net invoices (e.g. a 100%-off / free-gift promo that covers the
        // whole cart) have nothing to collect. The payment endpoint rejects a
        // zero amountPaid, so we finalise here instead: mark PAID and run the
        // same provisioning a real payment would trigger. Otherwise these sales
        // fail at checkout with a misleading "Payment failed".
        if (invoice.TotalNet <= 0m)
        {
            invoice.Status = "PAID";
            await _invoices.UpdateOneAsync(
                Builders<Invoice>.Filter.Eq(i => i.Id, invoice.Id),
                Builders<Invoice>.Update.Set(i => i.Status, "PAID"));

            await ProvisionPackagesFromInvoiceAsync(invoice);
            // Mirrors the payment path: may throw InsufficientStockException,
            // which the caller surfaces as a stock conflict.
            await DeductStockForMerchandiseLinesAsync(invoice);
        }

        return invoice;
    }

    public async Task<Invoice?> GetInvoiceByIdAsync(string id)
    {
        return await _invoices.Find(i => i.Id == id).FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<Invoice>> GetInvoicesByClientIdAsync(string clientId)
    {
        return await _invoices.Find(i => i.ClientId == clientId).ToListAsync();
    }

    public async Task<IReadOnlyList<RecentInvoiceDto>> GetRecentInvoicesAsync(int limit = 5)
    {
        // Grab the most recent invoices sorted by issue date descending.
        var invoices = await _invoices
            .Find(FilterDefinition<Invoice>.Empty)
            .SortByDescending(i => i.IssueDate)
            .Limit(limit)
            .ToListAsync();

        if (invoices.Count == 0)
            return Array.Empty<RecentInvoiceDto>();

        // Batch-resolve client names.
        var clientIds = invoices
            .Where(i => !string.IsNullOrWhiteSpace(i.ClientId))
            .Select(i => i.ClientId)
            .Distinct()
            .ToList();
        var clientNameMap = clientIds.Count == 0
            ? new Dictionary<string, string>()
            : (await _clients.Find(c => clientIds.Contains(c.Id)).ToListAsync())
                .ToDictionary(c => c.Id!, c => c.FullName ?? "Client");

        // Batch-resolve product names for a compact items summary.
        var allProductIds = invoices
            .SelectMany(i => i.Lines)
            .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
            .Select(l => l.ProductId!)
            .Distinct()
            .ToList();
        var productNameMap = allProductIds.Count == 0
            ? new Dictionary<string, string>()
            : (await _products.Find(p => allProductIds.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id!, p => p.Name ?? "Item");

        return invoices.Select(inv =>
        {
            // Build a short items summary: "Group 10-Pack, Yoga Mat" or "3 items"
            var lineNames = inv.Lines
                .Select(l => !string.IsNullOrWhiteSpace(l.Description) ? l.Description : productNameMap.TryGetValue(l.ProductId ?? "", out var n) ? n : "Item")
                .ToList();
            var summary = lineNames.Count <= 2
                ? string.Join(", ", lineNames)
                : $"{lineNames.Count} items";

            return new RecentInvoiceDto
            {
                Id = inv.Id!,
                InvoiceNumber = inv.InvoiceNumber,
                ClientName = clientNameMap.TryGetValue(inv.ClientId ?? "", out var cn) ? cn : "Walk-in",
                IssueDate = inv.IssueDate,
                ItemsSummary = summary,
                TotalNet = inv.TotalNet,
                Status = inv.Status,
            };
        }).ToList();
    }

    public async Task<Payment> AddPaymentAsync(string invoiceId, Payment payment)
    {
        await using var gate = await PaymentLock.TakeAsync(_db, "invoice:" + invoiceId);
        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync();
        if (invoice == null) throw new Exception("Invoice not found");

        var linkedIds = invoice.Lines.Select(l => l.AttendanceId).OfType<string>().ToList();
        if (payment.SettlementReference == null)
        {
            if (payment.PaymentMethod.Trim().ToUpperInvariant().StartsWith("SEPAY") ||
                payment.PaymentMethod.Trim().ToUpperInvariant().StartsWith("PAYOS") ||
                payment.PaymentMethod.Trim().ToUpperInvariant().StartsWith("STRIPE") ||
                invoice.PaymentMethod is "SEPAY" or "PAYOS" or "STRIPE" ||
                invoice.Notes?.StartsWith("Online package purchase", StringComparison.Ordinal) == true ||
                await _attendances.Find(a => linkedIds.Contains(a.Id!) &&
                    (a.PaymentMethod == "SEPAY_DEPOSIT" || a.PaymentMethod == "PAYOS_DEPOSIT" || a.PaymentMethod == "STRIPE_DEPOSIT" ||
                     a.PaymentMethod == "SEPAY_FULL" || a.PaymentMethod == "PAYOS_FULL" || a.PaymentMethod == "STRIPE_FULL")).AnyAsync())
                throw new InvalidOperationException("PAYMENT.USE_BALANCE_CHECKOUT");
            // Local POS may re-fire after a fully paid or 100%-discounted sale.
            // No additional ledger, email, inventory or package side effects.
            if (invoice.Status == "PAID" && payment.AmountPaid == 0)
            {
                payment.InvoiceId = invoiceId;
                return payment;
            }
        }
        var ledger = await _payments.Find(p => p.InvoiceId == invoiceId).ToListAsync();
        if (invoice.Status is not ("PARTIAL" or "UNPAID" or "PENDING") || payment.AmountPaid <= 0 ||
            ledger.Sum(p => p.AmountPaid) + payment.AmountPaid > invoice.TotalNet)
            throw new InvalidOperationException("PAYMENT.BALANCE_CHANGED");
        payment.InvoiceId = invoiceId;
        await _payments.InsertOneAsync(payment);

        // Keep the client's lifetime value live — it drives VIP status. AmountPaid
        // is negative for refunds, so this both grows and shrinks correctly.
        if (!string.IsNullOrWhiteSpace(invoice.ClientId) && payment.AmountPaid != 0)
            await _clients.UpdateOneAsync(c => c.Id == invoice.ClientId,
                Builders<Client>.Update.Inc(c => c.LifetimeValue, payment.AmountPaid));

        var allPayments = await _payments.Find(p => p.InvoiceId == invoiceId).ToListAsync();
        var totalPaid = allPayments.Sum(p => p.AmountPaid);

        var previousStatus = invoice.Status;
        if (totalPaid >= invoice.TotalNet) {
            invoice.Status = "PAID";
        } else if (totalPaid > 0) {
            invoice.Status = "PARTIAL";
        }

        await _invoices.UpdateOneAsync(i => i.Id == invoiceId, Builders<Invoice>.Update.Set(i => i.Status, invoice.Status));

        // P4-S04 — audit the payment itself plus a STATUS_CHANGE event when the
        // invoice transitions (UNPAID → PARTIAL/PAID, or PARTIAL → PAID).
        await _audit.LogAsync(
            action: "PAYMENT_RECEIVED",
            entityType: "Invoice",
            entityId: invoiceId,
            entityLabel: invoice.InvoiceNumber,
            metadata: new { payment.AmountPaid, payment.PaymentMethod, payment.PaymentDate, payment.LoggedByUserId, payment.SettlementReference },
            after: new { invoice.Status, totalPaid });

        if (previousStatus != invoice.Status)
        {
            await _audit.LogAsync(
                action: "STATUS_CHANGE",
                entityType: "Invoice",
                entityId: invoiceId,
                entityLabel: invoice.InvoiceNumber,
                before: new { Status = previousStatus },
                after: new { invoice.Status });
        }

        if (invoice.Status == "PAID" || invoice.Status == "PARTIAL")
        {
            if (previousStatus != "PARTIAL") await ProvisionPackagesFromInvoiceAsync(invoice);

            // Send the receipt email when the invoice transitions into PAID/PARTIAL
            // (i.e. on each genuine payment), so customers get a fresh PDF that
            // reflects the cumulative AmountReceived / AmountOwed at this moment.
            // Fire-and-forget: matches the booking-confirmation pattern; SMTP-disabled mode is silent.
            _ = TrySendReceiptEmailAsync(invoiceId);
        }

        // P2-S10: only emit the referee payout once the invoice fully settles.
        // Re-running on a partial→full transition is safe (unique index dedupes).
        if (invoice.Status == "PAID")
        {
            await UpsertRefereePayoutAsync(invoice);

            // P3-S14: deduct per-variant merchandise stock once, on the first
            // PAID transition. Idempotency latch via Invoice.StockDeductedAt so
            // re-firing on an already-paid invoice doesn't double-decrement.
            // Throws InsufficientStockException (→ HTTP 409 in controller) if
            // any line's SKU has gone below the required quantity since cart
            // assembly; partial decrements roll back before the throw.
            await DeductStockForMerchandiseLinesAsync(invoice);
        }

        // ── Sync Attendance record ──────────────────────────────────────────
        // When a booking-linked invoice receives a payment, sync AmountPaid
        // and AmountDueAtStudio back to the Attendance document so the
        // bookings list, roster, and class-detail panels reflect the true
        // settled state without a manual refresh or data mismatch.
        await SyncAttendancePaymentAsync(invoice, totalPaid);

        return payment;
    }

    /// <summary>
    /// When a payment is recorded against a booking-linked invoice, sync the
    /// cumulative totals back to each linked <see cref="Attendance"/> record so
    /// that the bookings list, class roster, and detail panels reflect the true
    /// settled state. Without this, the Attendance row retains its original
    /// <c>AmountDueAtStudio</c> from booking-creation time forever.
    /// </summary>
    private async Task SyncAttendancePaymentAsync(Invoice invoice, decimal totalPaid)
    {
        // Only booking-linked invoices have AttendanceId on their lines.
        var linkedAttendanceIds = invoice.Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.AttendanceId))
            .Select(l => l.AttendanceId!)
            .Distinct()
            .ToList();

        if (linkedAttendanceIds.Count == 0) return;

        var balanceDue = Math.Max(0, invoice.TotalNet - totalPaid);

        foreach (var attId in linkedAttendanceIds)
        {
            var update = Builders<Attendance>.Update
                .Set(a => a.AmountPaid, totalPaid)
                .Set(a => a.AmountDueAtStudio, balanceDue);

            await _attendances.UpdateOneAsync(a => a.Id == attId, update);
        }
    }

    /// <summary>
    /// P2-S10. If the invoice carries a <c>RefereePartnerId</c>, compute the
    /// commission across eligible lines and upsert a single
    /// <see cref="RefereePayout"/> row keyed on <c>(InvoiceId, PartnerId)</c>.
    /// Zero-amount results delete any prior row (e.g. eligibility was rolled
    /// back on the partner since the last payment).
    /// </summary>
    private async Task UpsertRefereePayoutAsync(Invoice invoice)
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
            : await _products.Find(p => productIds.Contains(p.Id)).ToListAsync();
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

    /// <summary>
    /// Best-effort receipt email dispatch. Runs after payment commit so the in-flight
    /// HTTP response is not blocked on SMTP latency. Any exception is swallowed and logged
    /// because email is non-critical relative to the payment record itself.
    /// </summary>
    private async Task TrySendReceiptEmailAsync(string invoiceId)
    {
        try
        {
            var (model, pdf) = await BuildReceiptAsync(invoiceId);
            if (string.IsNullOrWhiteSpace(model.ClientEmail)) return;

            await _emailService.SendReceiptAsync(model.ClientEmail!, model.ClientName, model, pdf);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[InvoiceService] Receipt email dispatch failed for invoice '{invoiceId}': {ex.Message}");
        }
    }

    public async Task<byte[]> RenderReceiptPdfAsync(string invoiceId)
    {
        var (_, pdf) = await BuildReceiptAsync(invoiceId);
        return pdf;
    }

    /// <summary>
    /// Compose the receipt model and render the PDF in one shot. Returned together
    /// so the email path doesn't have to re-query Mongo to obtain client metadata
    /// after the bytes are produced.
    /// </summary>
    private async Task<(InvoiceReceiptModel Model, byte[] Pdf)> BuildReceiptAsync(string invoiceId)
    {
        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException($"Invoice '{invoiceId}' not found.");

        var client = !string.IsNullOrWhiteSpace(invoice.ClientId)
            ? await _clients.Find(c => c.Id == invoice.ClientId).FirstOrDefaultAsync()
            : null;

        // Resolve a friendly description per line (product name beats raw ObjectId in a receipt).
        var productIds = invoice.Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
            .Select(l => l.ProductId)
            .Distinct()
            .ToList();

        var productMap = productIds.Count > 0
            ? (await _products.Find(p => productIds.Contains(p.Id!)).ToListAsync())
                .ToDictionary(p => p.Id!, p => p.Name)
            : new Dictionary<string, string>();

        var payments = await _payments.Find(p => p.InvoiceId == invoiceId).ToListAsync();

        var model = new InvoiceReceiptModel
        {
            InvoiceNumber = string.IsNullOrWhiteSpace(invoice.InvoiceNumber) ? "—" : invoice.InvoiceNumber,
            IssueDate = invoice.IssueDate,
            Status = invoice.Status,
            Notes = invoice.Notes,
            ClientName = client?.FullName ?? "Walk-in Client",
            ClientPhone = client?.PhoneNumber,
            ClientEmail = client?.Email,
            TotalGross = invoice.TotalGross,
            TotalDiscount = invoice.TotalDiscount,
            TotalTax = invoice.TotalTax,
            TotalNet = invoice.TotalNet,
            OnlineFeeAmount = invoice.OnlineFeeAmount,
            AmountReceived = payments.Sum(p => p.AmountPaid),
            Lines = invoice.Lines
                .OrderBy(l => l.CreatedAt)
                .Select(l => new InvoiceReceiptLine
                {
                    Description = !string.IsNullOrWhiteSpace(l.Description)
                        ? l.Description
                        : (productMap.TryGetValue(l.ProductId ?? string.Empty, out var name) && !string.IsNullOrWhiteSpace(name))
                            ? name
                            : "Item",
                    Quantity = l.Quantity,
                    UnitPrice = l.UnitPrice,
                    LineDiscount = l.LineDiscount,
                    LineTotal = l.LineTotal > 0 ? l.LineTotal : (l.UnitPrice * l.Quantity) - l.LineDiscount,
                })
                .ToList(),
            Payments = payments
                .OrderBy(p => p.PaymentDate)
                .Select(p => new InvoiceReceiptPayment
                {
                    PaymentDate = p.PaymentDate,
                    AmountPaid = p.AmountPaid,
                    PaymentMethod = p.PaymentMethod,
                })
                .ToList(),
            StudioName = "Soul Pilates Da Nang",
            // Studio contact lines stay generic until a SettingsService surface is plumbed in P2-S01.
            StudioContact = "soulpilates.com.vn",
        };

        model.AmountOwed = Math.Max(0, model.TotalNet - model.AmountReceived);

        var pdf = _documentRenderer.Render(new InvoiceReceiptDocument(), model);
        return (model, pdf);
    }

    internal async Task ProvisionPackagesFromInvoiceAsync(Invoice invoice)
    {
        foreach(var line in invoice.Lines)
        {
            if (line.ProductTypeSnapshot == "CLASS") continue;
            var product = line.PackageSnapshot ?? await _products.Find(p => p.Id == line.ProductId).FirstOrDefaultAsync();
            if (product == null) continue;

            if (product.Type != "PACKAGE" && product.Type != "FREELANCE_PACKAGE") continue;

            var credits = product.Credits > 0 ? product.Credits : 1;
            var validityDays = product.ValidityDays;

            // A single invoice line can carry Quantity > 1 (the POS merges
            // repeat purchases of the same product into one line). Each unit
            // must become its own wallet, otherwise buying "2× Group Package"
            // only activates a single package. Value-per-class is derived from
            // the per-unit price so it stays correct regardless of quantity.
            var units = line.Quantity > 0 ? line.Quantity : 1;
            var perUnitTotal = units > 0 ? line.LineTotal / units : line.LineTotal;

            for (var i = 0; i < units; i++)
            {
                var newWallet = new ClientPackage
                {
                    ClientId = invoice.ClientId,
                    InvoiceLineId = line.Id,
                    Format = product.FormatRestriction,
                    TotalCredits = credits,
                    CreditsRemaining = credits,
                    ActivationDate = DateTime.UtcNow,
                    // ValidityDays == 0 → open-ended package, no expiry date.
                    ExpiryDate = validityDays > 0 ? (DateTime?)DateTime.UtcNow.AddDays(validityDays) : null,
                    Status = "ACTIVE",
                    FractionalValuePerClass = credits > 0 ? (perUnitTotal / credits) : 0
                };

                await _clientPackages.InsertOneAsync(newWallet);

                // A package with "includes one free private class" grants a separate
                // PRIVATE-format credit, one per package unit, with the same validity
                // window. The instructor who later teaches this private class is paid
                // the SAME per-class commission base as the package's group credits
                // (owner rule): value it at the parent package's per-class value
                // (perUnitTotal / credits), NOT 0 and NOT the private drop-in. A 0
                // here would fall through to the drop-in in PayrollService's commission
                // resolution, over-paying the instructor.
                if (product.IncludesFreePrivateClass)
                {
                    await _clientPackages.InsertOneAsync(new ClientPackage
                    {
                        ClientId = invoice.ClientId,
                        InvoiceLineId = line.Id,
                        Format = "PRIVATE",
                        TotalCredits = 1,
                        CreditsRemaining = 1,
                        ActivationDate = DateTime.UtcNow,
                        ExpiryDate = validityDays > 0 ? (DateTime?)DateTime.UtcNow.AddDays(validityDays) : null,
                        Status = "ACTIVE",
                        FractionalValuePerClass = credits > 0 ? (perUnitTotal / credits) : 0m,
                        SourceNote = "FREE_PRIVATE:" + line.Id,
                    });
                }
            }
        }
    }

    /// <summary>
    /// P3-S14: deduct per-variant merchandise stock once per paid invoice.
    /// Idempotent via <see cref="Invoice.StockDeductedAt"/>. Aggregates qty
    /// per SKU first so two cart lines pointing at the same variant collapse
    /// to a single atomic decrement. On any oversold result, rolls back
    /// already-applied decrements and throws <see cref="InsufficientStockException"/>.
    /// </summary>
    internal async Task DeductStockForMerchandiseLinesAsync(Invoice invoice)
    {
        // Idempotency latch: already deducted on a prior call.
        if (invoice.StockDeductedAt is not null) return;

        // Resolve the product type for each line ProductId so we only touch MERCHANDISE rows.
        var productIds = invoice.Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
            .Select(l => l.ProductId!)
            .Distinct()
            .ToList();

        var typeById = productIds.Count == 0
            ? new Dictionary<string, string>()
            : (await _products.Find(p => productIds.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id!, p => p.Type);

        // Aggregate per SKU. A FREE_ITEM-style line with VariantId=null is skipped
        // (no SKU means there's nothing to decrement; the audit lives elsewhere).
        var perSku = new Dictionary<string, int>();
        foreach (var line in invoice.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.VariantId)) continue;
            if (string.IsNullOrWhiteSpace(line.ProductId)) continue;
            if (!typeById.TryGetValue(line.ProductId!, out var type) || type != "MERCHANDISE") continue;
            if (line.Quantity <= 0) continue;

            perSku[line.VariantId!] = perSku.GetValueOrDefault(line.VariantId!) + line.Quantity;
        }

        if (perSku.Count == 0)
        {
            // No merchandise lines on this invoice — stamp the latch anyway so
            // we don't re-scan the line list on every subsequent payment event.
            await _invoices.UpdateOneAsync(
                i => i.Id == invoice.Id,
                Builders<Invoice>.Update.Set(i => i.StockDeductedAt, DateTime.UtcNow));
            invoice.StockDeductedAt = DateTime.UtcNow;
            return;
        }

        // Deterministic order so rollback is predictable.
        var ordered = perSku.OrderBy(kv => kv.Key).ToList();
        var applied = new List<(string SkuId, int Qty)>();

        foreach (var (skuId, qty) in ordered)
        {
            var ok = await _skuService.TryDeductAsync(skuId, qty);
            if (!ok)
            {
                // Roll back everything we already deducted on this invoice,
                // then surface the diagnostic. Reading the post-failure stock
                // is best-effort; if the SKU was deleted mid-flight Available
                // simply reports 0.
                foreach (var (rbId, rbQty) in applied)
                {
                    await _skuService.IncrementAsync(rbId, rbQty);
                }

                var sku = await _skuService.GetByIdAsync(skuId);
                throw new InsufficientStockException(skuId, qty, sku?.StockQuantity ?? 0);
            }
            applied.Add((skuId, qty));
        }

        // Latch so this won't run again on a re-fired payment.
        var stamp = DateTime.UtcNow;
        await _invoices.UpdateOneAsync(
            i => i.Id == invoice.Id,
            Builders<Invoice>.Update.Set(i => i.StockDeductedAt, stamp));
        invoice.StockDeductedAt = stamp;
    }

    // ━━ Paginated Invoice List ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

    public async Task<PagedResult<InvoiceListDto>> ListInvoicesAsync(InvoiceListQuery query)
    {
        if (query.Page < 1) query.Page = 1;
        if (query.Limit < 1) query.Limit = 25;
        if (query.Limit > 100) query.Limit = 100;

        var fb = Builders<Invoice>.Filter;
        var filter = fb.Empty;

        if (!string.IsNullOrWhiteSpace(query.Status))
            filter &= fb.Eq(i => i.Status, query.Status.ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(query.ClientId))
            filter &= fb.Eq(i => i.ClientId, query.ClientId);
        if (query.DateFrom.HasValue)
            filter &= fb.Gte(i => i.IssueDate, query.DateFrom.Value);
        if (query.DateTo.HasValue)
            filter &= fb.Lte(i => i.IssueDate, query.DateTo.Value.Date.AddDays(1));
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim();
            var regex = new BsonRegularExpression(Regex.Escape(s), "i");

            // Pre-query clients matching the search term so we can include them in the MongoDB filter
            var matchingClientIds = await _clients.Find(
                Builders<Client>.Filter.Regex(c => c.FullName, regex)
            ).Project(c => c.Id).ToListAsync();

            var searchOr = new List<MongoDB.Driver.FilterDefinition<Invoice>>
            {
                fb.Regex(i => i.InvoiceNumber, regex),
                fb.Regex(i => i.Notes, regex),
            };
            if (matchingClientIds.Count > 0)
                searchOr.Add(fb.In(i => i.ClientId, matchingClientIds!));

            var sePayIds = await FindSePayInvoicesAsync(s);
            if (sePayIds.Count > 0) searchOr.Add(fb.In(i => i.Id, sePayIds));
            filter &= fb.Or(searchOr);
        }
        if (query.HasBookingLink == true)
            filter &= fb.ElemMatch(i => i.Lines, Builders<InvoiceLine>.Filter.Ne(l => l.AttendanceId, null));
        else if (query.HasBookingLink == false)
            filter &= fb.Not(fb.ElemMatch(i => i.Lines, Builders<InvoiceLine>.Filter.Ne(l => l.AttendanceId, null)));

        var totalCount = await _invoices.CountDocumentsAsync(filter);

        var sort = query.Sort?.ToLowerInvariant() switch
        {
            "totalnet" => query.Order == "asc"
                ? Builders<Invoice>.Sort.Ascending(i => i.TotalNet)
                : Builders<Invoice>.Sort.Descending(i => i.TotalNet),
            "invoicenumber" => query.Order == "asc"
                ? Builders<Invoice>.Sort.Ascending(i => i.InvoiceNumber)
                : Builders<Invoice>.Sort.Descending(i => i.InvoiceNumber),
            "status" => query.Order == "asc"
                ? Builders<Invoice>.Sort.Ascending(i => i.Status)
                : Builders<Invoice>.Sort.Descending(i => i.Status),
            _ => query.Order == "asc"
                ? Builders<Invoice>.Sort.Ascending(i => i.IssueDate)
                : Builders<Invoice>.Sort.Descending(i => i.IssueDate),
        };

        var invoices = await _invoices.Find(filter)
            .Sort(sort)
            .Skip((query.Page - 1) * query.Limit)
            .Limit(query.Limit)
            .ToListAsync();

        if (invoices.Count == 0)
            return new PagedResult<InvoiceListDto>
            {
                Items = new(),
                TotalCount = (int)totalCount,
                Page = query.Page,
                PageSize = query.Limit,
                TotalPages = (int)Math.Ceiling((double)totalCount / query.Limit),
            };

        // Batch-resolve client names
        var clientIds = invoices.Select(i => i.ClientId).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList();
        var clientMap = clientIds.Count == 0
            ? new Dictionary<string, string>()
            : (await _clients.Find(c => clientIds.Contains(c.Id)).ToListAsync())
                .ToDictionary(c => c.Id!, c => c.FullName ?? "Client");

        // Batch-resolve product names
        var allProductIds = invoices.SelectMany(i => i.Lines).Select(l => l.ProductId).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        var productMap = allProductIds.Count == 0
            ? new Dictionary<string, string>()
            : (await _products.Find(p => allProductIds.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id!, p => p.Name ?? "Item");

        // Batch-resolve payments for all invoices
        var invoiceIds = invoices.Select(i => i.Id!).ToList();
        var payments = await _payments.Find(Builders<Payment>.Filter.In(p => p.InvoiceId, invoiceIds)).ToListAsync();
        var paymentsByInvoice = payments.GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.ToList());

        var items = invoices.Select(inv =>
        {
            var lineNames = inv.Lines.Select(l => !string.IsNullOrWhiteSpace(l.Description) ? l.Description : productMap.TryGetValue(l.ProductId ?? "", out var n) ? n : "Item").ToList();
            var summary = lineNames.Count <= 2 ? string.Join(", ", lineNames) : $"{lineNames.Count} items";
            var invPayments = paymentsByInvoice.TryGetValue(inv.Id!, out var ps) ? ps : new List<Payment>();
            var totalPaid = invPayments.Sum(p => p.AmountPaid);
            var linkedLine = inv.Lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.AttendanceId));

            return new InvoiceListDto
            {
                Id = inv.Id!,
                InvoiceNumber = inv.InvoiceNumber,
                ClientId = inv.ClientId,
                ClientName = clientMap.TryGetValue(inv.ClientId ?? "", out var cn2) ? cn2 : "Walk-in",
                IssueDate = inv.IssueDate,
                Status = inv.Status,
                Subtotal = inv.TotalGross,
                TotalDiscount = inv.TotalDiscount,
                TotalNet = inv.TotalNet,
                TotalPaid = totalPaid,
                BalanceDue = Math.Max(0, inv.TotalNet - totalPaid),
                PaymentMethod = invPayments.FirstOrDefault()?.PaymentMethod,
                ItemsSummary = summary,
                LineCount = inv.Lines.Count,
                Notes = inv.Notes,
                OnlineFeeAmount = inv.OnlineFeeAmount,
                LinkedAttendanceId = linkedLine?.AttendanceId,
                LinkedSessionId = linkedLine?.CalendarSessionId,
            };
        }).ToList();

        return new PagedResult<InvoiceListDto>
        {
            Items = items,
            TotalCount = (int)totalCount,
            Page = query.Page,
            PageSize = query.Limit,
            TotalPages = (int)Math.Ceiling((double)totalCount / query.Limit),
        };
    }

    private IMongoCollection<PayOsAttempt> OnlineOrders => _db.GetCollection<PayOsAttempt>("PayOsAttempts");
    private IMongoCollection<BsonDocument> SePayEvents => _db.GetCollection<BsonDocument>("SePayEvents");

    private async Task<List<string>> FindSePayInvoicesAsync(string term)
    {
        var refs = await SePayEvents.Find(Builders<BsonDocument>.Filter.Eq("Success", true) &
                Builders<BsonDocument>.Filter.Regex("ReferenceCode", new BsonRegularExpression("^" + Regex.Escape(term) + "$", "i")))
            .Project(Builders<BsonDocument>.Projection.Include("OrderCode")).ToListAsync();
        var codes = refs.Select(x => x["OrderCode"].AsInt64).ToList();
        var upper = term.ToUpperInvariant();
        var f = Builders<PayOsAttempt>.Filter;
        var match = f.In(o => o.OrderCode, codes);
        var isCode = Regex.IsMatch(upper, @"\A[A-Z]{2,6}[0-9]{13}\z");
        if (isCode)
            match |= f.Eq(o => o.OrderCode, long.Parse(upper[^13..], CultureInfo.InvariantCulture)) &
                f.Eq("Qr.Description", upper);
        if (codes.Count == 0 && !isCode) return [];
        return await OnlineOrders.Find(f.Eq(o => o.Provider, "SEPAY") & match).Project(o => o.InvoiceId).ToListAsync();
    }

    // ━━ Invoice Detail ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

    public async Task<InvoiceDetailDto?> GetInvoiceDetailAsync(string id)
    {
        var inv = await _invoices.Find(i => i.Id == id).FirstOrDefaultAsync();
        if (inv == null) return null;

        // Resolve client name
        var client = await _clients.Find(c => c.Id == inv.ClientId).FirstOrDefaultAsync();
        var clientName = client?.FullName ?? "Walk-in";

        // Resolve product names
        var prodIds = inv.Lines.Select(l => l.ProductId).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        var prodMap = prodIds.Count == 0
            ? new Dictionary<string, string>()
            : (await _products.Find(p => prodIds.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id!, p => p.Name ?? "Item");

        // Get payments
        var payments = await _payments.Find(p => p.InvoiceId == id).SortBy(p => p.PaymentDate).ToListAsync();
        var totalPaid = payments.Sum(p => p.AmountPaid);

        var transfers = (await OnlineOrders.Find(o => o.InvoiceId == id && o.Provider == "SEPAY" && o.Status == "PAID")
            .ToListAsync()).ToDictionary(o => o.PaymentId);
        var eventIds = transfers.Values.Select(o => o.Reference).OfType<string>().ToArray();
        var references = (await SePayEvents.Find(Builders<BsonDocument>.Filter.In("_id", eventIds)).ToListAsync())
            .ToDictionary(e => e["_id"].AsString, e => e.GetValue("ReferenceCode", "").AsString);

        // Staff can correct the recorded tender. The booking remains the source
        // of truth for whether this invoice must use deposit balance collection.
        var attendanceId = inv.Lines.Count == 1 ? inv.Lines[0].AttendanceId : null;
        var isOnlineDeposit = inv.Status is "PAID" or "PARTIAL" && !string.IsNullOrEmpty(attendanceId) &&
            await _attendances.Find(a => a.Id == attendanceId && a.ClientId == inv.ClientId &&
                (a.PaymentMethod == "SEPAY_DEPOSIT" || a.PaymentMethod == "PAYOS_DEPOSIT" || a.PaymentMethod == "STRIPE_DEPOSIT")).AnyAsync();

        var reversed = payments.Where(p => p.ReversesPaymentId != null).Select(p => p.ReversesPaymentId).ToHashSet();
        var canUndo = isOnlineDeposit && inv.Status == "PAID" && totalPaid == inv.TotalNet &&
            inv.RefereePartnerId == null && inv.Lines[0].ProductTypeSnapshot != "MERCHANDISE" &&
            !payments.Any(p => p.AmountPaid < 0 && p.ReversesPaymentId == null);
        return new InvoiceDetailDto
        {
            IsOnlineDeposit = isOnlineDeposit,
            Id = inv.Id!,
            InvoiceNumber = inv.InvoiceNumber,
            ClientId = inv.ClientId,
            ClientName = clientName,
            IssueDate = inv.IssueDate,
            Status = inv.Status,
            TotalGross = inv.TotalGross,
            TotalDiscount = inv.TotalDiscount,
            TotalTax = inv.TotalTax,
            TotalNet = inv.TotalNet,
            TotalPaid = totalPaid,
            BalanceDue = Math.Max(0, inv.TotalNet - totalPaid),
            Notes = inv.Notes,
            PaymentMethod = inv.PaymentMethod,
            OnlineFeeAmount = inv.OnlineFeeAmount,
            Lines = inv.Lines.Select(l => new InvoiceLineDetailDto
            {
                ProductId = l.ProductId,
                ProductName = !string.IsNullOrWhiteSpace(l.Description) ? l.Description : prodMap.TryGetValue(l.ProductId ?? "", out var n) ? n : "Item",
                VariantId = l.VariantId,
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                LineDiscount = l.LineDiscount,
                LineTotal = l.LineTotal,
                AttendanceId = l.AttendanceId,
                CalendarSessionId = l.CalendarSessionId,
                ProductTypeSnapshot = l.ProductTypeSnapshot,
            }).ToList(),
            Payments = payments.Select(p => new InvoicePaymentDto
            {
                SePayCode = transfers.GetValueOrDefault(p.Id!)?.Qr?.Description,
                PaymentPurpose = transfers.GetValueOrDefault(p.Id!)?.Purpose,
                BankReference = references.GetValueOrDefault(transfers.GetValueOrDefault(p.Id!)?.Reference ?? ""),
                IsReversed = reversed.Contains(p.Id),
                ReversesPaymentId = p.ReversesPaymentId,
                ReversalReason = p.ReversalReason,
                CanUndoCashBalance = canUndo && !reversed.Contains(p.Id) && p.AmountPaid > 0 &&
                    p.PaymentMethod == "CASH" && p.SettlementReference?.StartsWith("CASH:cash:", StringComparison.Ordinal) == true,
                Id = p.Id!,
                PaymentDate = p.PaymentDate,
                AmountPaid = p.AmountPaid,
                PaymentMethod = p.PaymentMethod,
            }).ToList(),
        };
    }

    // ━━ Void Invoice ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

    private async Task<PaymentLock?> LockOnlineBookingAsync(string invoiceId)
    {
        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync();
        var booking = invoice?.Lines.FirstOrDefault(l => l.AttendanceId != null)?.AttendanceId;
        if (booking == null) return null;
        var gate = await PaymentLock.TakeAsync(_db, "booking:" + booking);
        try
        {
            await PaymentLock.EnsureMovableAsync(_db, booking);
            if (!await _invoices.Find(i => i.Id == invoiceId && i.Lines.Any(l => l.AttendanceId == booking)).AnyAsync())
                throw new InvalidOperationException("PAYMENT.BOOKING_CHANGED");
            return gate;
        }
        catch { await gate.DisposeAsync(); throw; }
    }

    public async Task<bool> VoidInvoiceAsync(string invoiceId, string reason)
    {
        await using var bookingGate = await LockOnlineBookingAsync(invoiceId);
        await using var gate = await PaymentLock.TakeAsync(_db, "invoice:" + invoiceId);
        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync();
        if (invoice == null) return false;
        if (invoice.PaymentMethod is "SEPAY" or "PAYOS" or "STRIPE")
            throw new InvalidOperationException("Record a verified refund for a paid online invoice.");
        if (invoice.Status == "VOIDED") return true; // already voided

        var update = Builders<Invoice>.Update
            .Set(i => i.Status, "VOIDED")
            .Set(i => i.Notes, $"[VOIDED] {reason}" + (string.IsNullOrWhiteSpace(invoice.Notes) ? "" : $"\n\nOriginal notes: {invoice.Notes}"));

        var result = await _invoices.UpdateOneAsync(i => i.Id == invoiceId, update);
        if (result.ModifiedCount > 0)
        {
            // Voiding cancels the sale, so its payments must stop counting as
            // revenue (the dashboard + P&L sum Payment records). The audit trail —
            // the original PAYMENT_RECEIVED events plus this VOID — preserves the
            // history, so removing the payment docs is a clean revenue reversal.
            var voidedPayments = await _payments.Find(p => p.InvoiceId == invoiceId).ToListAsync();
            var voidedTotal = voidedPayments.Sum(p => p.AmountPaid);
            var removedPayments = await _payments.DeleteManyAsync(p => p.InvoiceId == invoiceId);

            // Pull the voided revenue back out of the client's lifetime value (VIP driver).
            if (!string.IsNullOrWhiteSpace(invoice.ClientId) && voidedTotal != 0)
                await _clients.UpdateOneAsync(c => c.Id == invoice.ClientId,
                    Builders<Client>.Update.Inc(c => c.LifetimeValue, -voidedTotal));

            await _audit.LogAsync(
                action: "VOID",
                entityType: "Invoice",
                entityId: invoiceId,
                entityLabel: invoice.InvoiceNumber,
                after: new { reason, previousStatus = invoice.Status, removedPayments = removedPayments.DeletedCount });
        }
        return result.ModifiedCount > 0;
    }

    // ━━ Refund Invoice ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

    public async Task<object> RefundInvoiceAsync(string invoiceId, decimal amount, string refundMethod, string reason)
    {
        await using var bookingGate = await LockOnlineBookingAsync(invoiceId);
        await using var gate = await PaymentLock.TakeAsync(_db, "invoice:" + invoiceId);
        if (amount <= 0)
            throw new InvalidOperationException("Refund amount must be greater than zero.");

        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("Invoice not found.");

        if (invoice.Status == "VOIDED")
            throw new InvalidOperationException("Cannot refund a voided invoice.");

        // Check how much has been paid
        var allPayments = await _payments.Find(p => p.InvoiceId == invoiceId).ToListAsync();
        var totalPaid = allPayments.Sum(p => p.AmountPaid);
        
        if (amount > totalPaid)
            throw new InvalidOperationException($"Refund amount ({amount:N0}) exceeds total paid ({totalPaid:N0}).");

        // Create a negative "refund" payment entry
        var refundPayment = new Payment
        {
            InvoiceId = invoiceId,
            AmountPaid = -amount,
            PaymentDate = DateTime.UtcNow,
            PaymentMethod = refundMethod,
        };
        await _payments.InsertOneAsync(refundPayment);

        // Pull the refunded amount back out of the client's lifetime value (VIP driver).
        if (!string.IsNullOrWhiteSpace(invoice.ClientId) && amount != 0)
            await _clients.UpdateOneAsync(c => c.Id == invoice.ClientId,
                Builders<Client>.Update.Inc(c => c.LifetimeValue, -amount));

        // Recalculate
        var newTotalPaid = totalPaid - amount;
        string newStatus;
        if (newTotalPaid <= 0)
            newStatus = "REFUNDED";
        else if (newTotalPaid >= invoice.TotalNet)
            newStatus = "PAID";
        else
            newStatus = "PARTIAL";

        var noteSuffix = $"\n[REFUND] {amount:N0} ₫ via {refundMethod}: {reason}";
        var update = Builders<Invoice>.Update
            .Set(i => i.Status, newStatus)
            .Set(i => i.Notes, (invoice.Notes ?? "") + noteSuffix);
        await _invoices.UpdateOneAsync(i => i.Id == invoiceId, update);

        await SyncAttendancePaymentAsync(invoice, newTotalPaid);
        await _audit.LogAsync(
            action: "REFUND",
            entityType: "Invoice",
            entityId: invoiceId,
            entityLabel: invoice.InvoiceNumber,
            after: new { amount, refundMethod, reason, previousStatus = invoice.Status, newStatus });

        return new
        {
            refundedAmount = amount,
            newTotalPaid = newTotalPaid,
            newStatus,
            refundPaymentId = refundPayment.Id,
        };
    }

    private static readonly HashSet<string> ValidCorrectedPaymentMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "CASH", "BANK_TRANSFER", "MOMO", "ZALO_PAY", "CREDIT_CARD", "STRIPE", "SEPAY", "PAYOS", "WISE",
    };

    public async Task<InvoiceDetailDto> UpdatePaymentMethodAsync(string invoiceId, string paymentId, string newMethod, string? reason)
    {
        await using var gate = await PaymentLock.TakeAsync(_db, "invoice:" + invoiceId);
        newMethod = newMethod.Trim().ToUpperInvariant();
        if (!ValidCorrectedPaymentMethods.Contains(newMethod))
            throw new InvalidOperationException($"'{newMethod}' is not a valid payment method.");

        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("Invoice not found.");
        var payment = await _payments.Find(p => p.Id == paymentId && p.InvoiceId == invoiceId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("Payment not found on this invoice.");

        if (payment.ReversesPaymentId != null ||
            await _payments.Find(p => p.InvoiceId == invoiceId && p.ReversesPaymentId == paymentId).AnyAsync())
            throw new InvalidOperationException("Cannot change a reversed payment.");
        var previousMethod = payment.PaymentMethod;
        if (!string.Equals(previousMethod, newMethod, StringComparison.OrdinalIgnoreCase))
        {
            await _payments.UpdateOneAsync(
                p => p.Id == paymentId,
                Builders<Payment>.Update.Set(p => p.PaymentMethod, newMethod));

            // Re-sync the invoice's denormalised PaymentMethod from the earliest
            // payment — matches how the invoice list already derives it live.
            var allPayments = await _payments.Find(p => p.InvoiceId == invoiceId).SortBy(p => p.PaymentDate).ToListAsync();
            var earliestMethod = allPayments.FirstOrDefault()?.PaymentMethod;
            await _invoices.UpdateOneAsync(
                i => i.Id == invoiceId,
                Builders<Invoice>.Update.Set(i => i.PaymentMethod, earliestMethod));

            await _audit.LogAsync(
                action: "PAYMENT_METHOD_CORRECTED",
                entityType: "Invoice",
                entityId: invoiceId,
                entityLabel: invoice.InvoiceNumber,
                before: new { paymentId, paymentMethod = previousMethod },
                after: new { paymentId, paymentMethod = newMethod },
                metadata: new { reason });
        }

        return (await GetInvoiceDetailAsync(invoiceId))!;
    }
}
