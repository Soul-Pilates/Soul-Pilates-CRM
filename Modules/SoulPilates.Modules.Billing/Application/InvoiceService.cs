using MongoDB.Bson;
using System.Text.RegularExpressions;
using SoulPilates.Modules.Billing.Contracts;
using SoulPilates.SharedKernel;
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Billing.Application;

internal sealed class InvoiceService(
    IMongoDatabase db, IReceiptRenderer renderer, IReceiptEmail email, IMerchandiseSkuService skus, IAuditLogger audit,
    IInvoicePayments ledgerStore, IInvoiceBookings bookings, IInvoiceReferrals referrals, IPackageProvisioning provisioning,
    IProductService catalog, IClientDirectory directory) : IInvoiceService
{
    private readonly IMongoCollection<Invoice> _invoices = OpenInvoices(db);

    private static IMongoCollection<Invoice> OpenInvoices(IMongoDatabase database)
    {
        var collection = database.GetCollection<Invoice>("Invoices");
        var f = Builders<Invoice>.Filter;
        collection.Indexes.CreateOne(new CreateIndexModel<Invoice>(
            Builders<Invoice>.IndexKeys.Ascending(i => i.InvoiceNumber),
            new CreateIndexOptions<Invoice> {
                Name = "ux_studio_invoice_number", Unique = true,
                PartialFilterExpression = f.Gte(i => i.InvoiceNumber, "SP-INV-") & f.Lt(i => i.InvoiceNumber, "SP-INV.")
            }));
        return collection;
    }

    public async Task<Invoice> CreateInvoiceAsync(Invoice invoice)
    {
        var linked = invoice.Lines.Select(l => l.AttendanceId).OfType<string>().ToList();
        if (linked.Count > 0 && invoice.PaymentMethod is not ("SEPAY" or "PAYOS" or "STRIPE") &&
            await bookings.RequiresOnlineCheckoutAsync(linked, includeReserved: true))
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
            : (await catalog.ListByIdsAsync(productIdsForSnapshot))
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
        var gates = new List<IAsyncDisposable>();
        try
        {
            foreach (var id in linked.Distinct().Order(StringComparer.Ordinal))
                gates.Add(await ledgerStore.TakeAsync("invoice-attendance:" + id));
            if (linked.Count > 0 && await _invoices.Find(i => i.Status != "VOIDED" &&
                    i.Lines.Any(l => l.AttendanceId != null && linked.Contains(l.AttendanceId))).AnyAsync())
                throw new InvalidOperationException("INVOICE.BOOKING_ALREADY_INVOICED");

            if (string.IsNullOrWhiteSpace(invoice.InvoiceNumber))
            {
                invoice.InvoiceNumber = await ledgerStore.NumberAsync(invoice);
            }
            await _invoices.InsertOneAsync(invoice);
        }
        finally
        {
            foreach (var gate in gates) await gate.DisposeAsync();
        }

        // P4-S04 — audit the new invoice. EntityLabel = the human-readable number
        // so the timeline reads "created INV-260511-0001" rather than an ObjectId.
        await audit.LogAsync(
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
            : (await directory.ListByIdsAsync(clientIds))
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
            : (await catalog.ListByIdsAsync(allProductIds))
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
        await using var gate = await ledgerStore.TakeAsync("invoice:" + invoiceId);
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
                await bookings.RequiresOnlineCheckoutAsync(linkedIds, includeReserved: false))
                throw new InvalidOperationException("PAYMENT.USE_BALANCE_CHECKOUT");
            // Local POS may re-fire after a fully paid or 100%-discounted sale.
            // No additional ledger, email, inventory or package side effects.
            if (invoice.Status == "PAID" && payment.AmountPaid == 0)
            {
                payment.InvoiceId = invoiceId;
                return payment;
            }
        }
        var invoiceLedger = await ledgerStore.ListAsync(invoiceId);
        if (invoice.Status is not ("PARTIAL" or "UNPAID" or "PENDING") || payment.AmountPaid <= 0 ||
            invoiceLedger.Sum(p => p.AmountPaid) + payment.AmountPaid > invoice.TotalNet)
            throw new InvalidOperationException("PAYMENT.BALANCE_CHANGED");
        payment.InvoiceId = invoiceId;
        await ledgerStore.InsertAsync(payment);

        // Keep the client's lifetime value live — it drives VIP status. AmountPaid
        // is negative for refunds, so this both grows and shrinks correctly.
        if (!string.IsNullOrWhiteSpace(invoice.ClientId) && payment.AmountPaid != 0)
            await directory.AdjustLifetimeValueAsync(invoice.ClientId, payment.AmountPaid);

        var allPayments = await ledgerStore.ListAsync(invoiceId);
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
        await audit.LogAsync(
            action: "PAYMENT_RECEIVED",
            entityType: "Invoice",
            entityId: invoiceId,
            entityLabel: invoice.InvoiceNumber,
            metadata: new { payment.AmountPaid, payment.PaymentMethod, payment.PaymentDate, payment.LoggedByUserId, payment.SettlementReference },
            after: new { invoice.Status, totalPaid });

        if (previousStatus != invoice.Status)
        {
            await audit.LogAsync(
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
            await referrals.UpsertAsync(invoice);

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
            await bookings.SyncPaymentAsync(attId, totalPaid, balanceDue);
        }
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

            await email.SendReceiptAsync(model.ClientEmail!, model.ClientName, model, pdf);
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
            ? await directory.GetByIdAsync(invoice.ClientId)
            : null;

        // Resolve a friendly description per line (product name beats raw ObjectId in a receipt).
        var productIds = invoice.Lines
            .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
            .Select(l => l.ProductId)
            .Distinct()
            .ToList();

        var productMap = productIds.Count > 0
            ? (await catalog.ListByIdsAsync(productIds))
                .ToDictionary(p => p.Id!, p => p.Name)
            : new Dictionary<string, string>();

        var payments = await ledgerStore.ListAsync(invoiceId);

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

        var pdf = renderer.Render(model);
        return (model, pdf);
    }

    internal async Task ProvisionPackagesFromInvoiceAsync(Invoice invoice)
    {
        foreach(var line in invoice.Lines)
        {
            if (line.ProductTypeSnapshot == "CLASS") continue;
            var product = line.PackageSnapshot ?? await catalog.GetProductByIdAsync(line.ProductId);
            if (product == null) continue;

            await provisioning.ProvisionAsync(invoice.ClientId, line.Id, product, line.Quantity, line.LineTotal);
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
            : (await catalog.ListByIdsAsync(productIds))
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
            var ok = await skus.TryDeductAsync(skuId, qty);
            if (!ok)
            {
                // Roll back everything we already deducted on this invoice,
                // then surface the diagnostic. Reading the post-failure stock
                // is best-effort; if the SKU was deleted mid-flight Available
                // simply reports 0.
                foreach (var (rbId, rbQty) in applied)
                {
                    await skus.IncrementAsync(rbId, rbQty);
                }

                var sku = await skus.GetByIdAsync(skuId);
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
            var matchingClientIds = await directory.FindIdsByNameAsync(s);

            var searchOr = new List<MongoDB.Driver.FilterDefinition<Invoice>>
            {
                fb.Regex(i => i.InvoiceNumber, regex),
                fb.Regex(i => i.Notes, regex),
            };
            if (matchingClientIds.Count > 0)
                searchOr.Add(fb.In(i => i.ClientId, matchingClientIds!));

            var sePayIds = await ledgerStore.FindSePayInvoicesAsync(s);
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
            : (await directory.ListByIdsAsync(clientIds))
                .ToDictionary(c => c.Id!, c => c.FullName ?? "Client");

        // Batch-resolve product names
        var allProductIds = invoices.SelectMany(i => i.Lines).Select(l => l.ProductId).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        var productMap = allProductIds.Count == 0
            ? new Dictionary<string, string>()
            : (await catalog.ListByIdsAsync(allProductIds))
                .ToDictionary(p => p.Id!, p => p.Name ?? "Item");

        // Batch-resolve payments for all invoices
        var invoiceIds = invoices.Select(i => i.Id!).ToList();
        var payments = await ledgerStore.ListAsync(invoiceIds);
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

    // ━━ Invoice Detail ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

    public async Task<InvoiceDetailDto?> GetInvoiceDetailAsync(string id)
    {
        var inv = await _invoices.Find(i => i.Id == id).FirstOrDefaultAsync();
        if (inv == null) return null;

        // Resolve client name
        var client = await directory.GetByIdAsync(inv.ClientId);
        var clientName = client?.FullName ?? "Walk-in";

        // Resolve product names
        var prodIds = inv.Lines.Select(l => l.ProductId).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        var prodMap = prodIds.Count == 0
            ? new Dictionary<string, string>()
            : (await catalog.ListByIdsAsync(prodIds))
                .ToDictionary(p => p.Id!, p => p.Name ?? "Item");

        // Get payments
        var payments = await ledgerStore.ListAsync(id, chronological: true);
        var totalPaid = payments.Sum(p => p.AmountPaid);

        var transfers = await ledgerStore.TransfersAsync(id);

        // Staff can correct the recorded tender. The booking remains the source
        // of truth for whether this invoice must use deposit balance collection.
        var attendanceId = inv.Lines.Count == 1 ? inv.Lines[0].AttendanceId : null;
        var isOnlineDeposit = inv.Status is "PAID" or "PARTIAL" && !string.IsNullOrEmpty(attendanceId) &&
            await bookings.IsOnlineDepositAsync(attendanceId, inv.ClientId);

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
                SePayCode = transfers.GetValueOrDefault(p.Id!)?.Code,
                PaymentPurpose = transfers.GetValueOrDefault(p.Id!)?.Purpose,
                BankReference = transfers.GetValueOrDefault(p.Id!)?.BankReference,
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

    private async Task<IAsyncDisposable?> LockOnlineBookingAsync(string invoiceId)
    {
        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync();
        var booking = invoice?.Lines.FirstOrDefault(l => l.AttendanceId != null)?.AttendanceId;
        if (booking == null) return null;
        var gate = await ledgerStore.TakeAsync("booking:" + booking);
        try
        {
            await ledgerStore.EnsureMovableAsync(booking);
            if (!await _invoices.Find(i => i.Id == invoiceId && i.Lines.Any(l => l.AttendanceId == booking)).AnyAsync())
                throw new InvalidOperationException("PAYMENT.BOOKING_CHANGED");
            return gate;
        }
        catch { await gate.DisposeAsync(); throw; }
    }

    public async Task<bool> VoidInvoiceAsync(string invoiceId, string reason)
    {
        await using var bookingGate = await LockOnlineBookingAsync(invoiceId);
        await using var gate = await ledgerStore.TakeAsync("invoice:" + invoiceId);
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
            var voidedPayments = await ledgerStore.ListAsync(invoiceId);
            var voidedTotal = voidedPayments.Sum(p => p.AmountPaid);
            var removedPayments = await ledgerStore.DeleteAsync(invoiceId);

            // Pull the voided revenue back out of the client's lifetime value (VIP driver).
            if (!string.IsNullOrWhiteSpace(invoice.ClientId) && voidedTotal != 0)
                await directory.AdjustLifetimeValueAsync(invoice.ClientId, -voidedTotal);

            await audit.LogAsync(
                action: "VOID",
                entityType: "Invoice",
                entityId: invoiceId,
                entityLabel: invoice.InvoiceNumber,
                after: new { reason, previousStatus = invoice.Status, removedPayments });
        }
        return result.ModifiedCount > 0;
    }

    // ━━ Refund Invoice ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

    public async Task<object> RefundInvoiceAsync(string invoiceId, decimal amount, string refundMethod, string reason)
    {
        await using var bookingGate = await LockOnlineBookingAsync(invoiceId);
        await using var gate = await ledgerStore.TakeAsync("invoice:" + invoiceId);
        if (amount <= 0)
            throw new InvalidOperationException("Refund amount must be greater than zero.");

        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("Invoice not found.");

        if (invoice.Status == "VOIDED")
            throw new InvalidOperationException("Cannot refund a voided invoice.");

        // Check how much has been paid
        var allPayments = await ledgerStore.ListAsync(invoiceId);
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
        await ledgerStore.InsertAsync(refundPayment);

        // Pull the refunded amount back out of the client's lifetime value (VIP driver).
        if (!string.IsNullOrWhiteSpace(invoice.ClientId) && amount != 0)
            await directory.AdjustLifetimeValueAsync(invoice.ClientId, -amount);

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
        await audit.LogAsync(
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
        await using var gate = await ledgerStore.TakeAsync("invoice:" + invoiceId);
        newMethod = newMethod.Trim().ToUpperInvariant();
        if (!ValidCorrectedPaymentMethods.Contains(newMethod))
            throw new InvalidOperationException($"'{newMethod}' is not a valid payment method.");

        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("Invoice not found.");
        var payment = (await ledgerStore.ListAsync(invoiceId)).FirstOrDefault(p => p.Id == paymentId)
            ?? throw new InvalidOperationException("Payment not found on this invoice.");

        if (payment.ReversesPaymentId != null ||
            (await ledgerStore.ListAsync(invoiceId)).Any(p => p.ReversesPaymentId == paymentId))
            throw new InvalidOperationException("Cannot change a reversed payment.");
        var previousMethod = payment.PaymentMethod;
        if (!string.Equals(previousMethod, newMethod, StringComparison.OrdinalIgnoreCase))
        {
            await ledgerStore.UpdateMethodAsync(paymentId, newMethod);

            // Re-sync the invoice's denormalised PaymentMethod from the earliest
            // payment — matches how the invoice list already derives it live.
            var allPayments = await ledgerStore.ListAsync(invoiceId, chronological: true);
            var earliestMethod = allPayments.FirstOrDefault()?.PaymentMethod;
            await _invoices.UpdateOneAsync(
                i => i.Id == invoiceId,
                Builders<Invoice>.Update.Set(i => i.PaymentMethod, earliestMethod));

            await audit.LogAsync(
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
