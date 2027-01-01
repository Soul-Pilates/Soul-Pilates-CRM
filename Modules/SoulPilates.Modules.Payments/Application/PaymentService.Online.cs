using SoulPilates.Modules.Payments.Contracts;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace SoulPilates.Modules.Payments.Application;

internal sealed partial class PaymentService
{
    private IPayOsGateway Gateway => _gateway ?? throw new InvalidOperationException("PAYOS.DISABLED");
    private IMongoCollection<PayOsAttempt> Orders => _db.GetCollection<PayOsAttempt>("PayOsAttempts");
    private IMongoCollection<Payment> Ledger => _db.GetCollection<Payment>("Payments");
    private IMongoCollection<PaymentReview> Reviews => _db.GetCollection<PaymentReview>("PaymentReviews");
    private static string NewId() => ObjectId.GenerateNewId().ToString();

    private async Task RequireOnlineAsync(string? channel = null)
    {
        if (channel != null)
        {
            if (_sePay == null || _checkoutGateway == null || !(await _settingsService.GetAsync()).AllowOnlinePayment)
                throw new InvalidOperationException("PAYMENT.METHOD_DISABLED");
            var enabled = await _checkoutGateway.ChannelsAsync();
            if (!(channel == CheckoutChannel.Card && enabled.Card || channel == CheckoutChannel.Napas && enabled.Napas))
                throw new InvalidOperationException("PAYMENT.METHOD_DISABLED");
            return;
        }
        if (!(await _settingsService.GetAsync()).AllowOnlinePayment || !(_sePay != null ? (await _sePay.LoadAsync()).Enabled : (await Gateway.StatusAsync()).Enabled))
            throw new InvalidOperationException(_sePay == null ? "PAYOS.DISABLED" : "SEPAY.DISABLED");
    }

    private static PayOsAttempt NewOrder(string scope, string purpose, string clientId, decimal amount, DateTime expiry)
    {
        if (amount <= 0 || amount != decimal.Truncate(amount) || amount > int.MaxValue)
            throw new InvalidOperationException("PAYOS.INVALID_AMOUNT");
        return new()
        {
            // Below JS Number.MAX_SAFE_INTEGER. The Mongo primary key rejects collisions before dispatch.
            OrderCode = Random.Shared.NextInt64(1000000000000L, 9000000000000L),
            Scope = scope, Purpose = purpose, ClientId = clientId, Amount = amount,
            Gross = amount, PaymentId = NewId(), InvoiceId = NewId(), ExpiresAt = expiry
        };
    }

    private static PayOsLink Present(PayOsAttempt order) => new(order.OrderCode, order.Status,
        order.Amount, order.ExpiresAt, order.Status == "PENDING" ? order.CheckoutUrl : null,
        order.Status == "PENDING" ? order.LinkId : null, order.Status == "PENDING" ? order.Qr : null);

    private Task SaveAsync(PayOsAttempt order) => Orders.ReplaceOneAsync(x => x.OrderCode == order.OrderCode, order);

    private async Task<PayOsLink> StartAsync(PayOsAttempt order)
    {
        if (_sePay != null)
        {
            order.Provider = "SEPAY";
            order.LinkId = Guid.NewGuid().ToString("N");
            await using var merchant = await PaymentLock.TakeAsync(_db, SePaySettings.Lock);
            await _numbers.AssignAsync(order);
            if (order.GatewayMethod == null) order.Qr = (await _sePay.LoadAsync()).CreateQr(order);
            order.Status = "PENDING";
            var link = await PresentCheckoutAsync(order);
            await Orders.InsertOneAsync(order);
            return link;
        }
        await Orders.InsertOneAsync(order);
        // A timeout is ambiguous. Keep CREATING for GET reconciliation, never issue a second request blindly.
        PayOsResult result;
        try { result = await Gateway.CreateAsync(order); }
        catch (PayOsRejectedException)
        {
            order.Status = "REJECTED";
            await SaveAsync(order);
            throw;
        }
        order.Status = "PENDING";
        order.LinkId = result.LinkId;
        order.CheckoutUrl = result.CheckoutUrl;
        order.Qr = result.Qr;
        await SaveAsync(order);
        return Present(order);
    }

    private async Task ReviewAsync(PaymentReview review)
    {
        await Reviews.UpdateOneAsync(r => r.Id == review.Id,
            Builders<PaymentReview>.Update.SetOnInsert(r => r.CreatedAt, review.CreatedAt)
                .SetOnInsert(r => r.Code, review.Code).SetOnInsert(r => r.BankReference, review.BankReference)
                .SetOnInsert(r => r.Reason, review.Reason).SetOnInsert(r => r.Amount, review.Amount)
                .SetOnInsert(r => r.Expected, review.Expected).SetOnInsert(r => r.Provider, review.Provider)
                .SetOnInsert(r => r.InvoiceId, review.InvoiceId).SetOnInsert(r => r.Reference, review.Reference)
                .SetOnInsert(r => r.AttendanceId, review.AttendanceId), new UpdateOptions { IsUpsert = true });
        _logger.LogWarning("Payment reconciliation required for {ReviewId}: {Reason}", review.Id, review.Reason);
    }

    private async Task FlagAsync(PayOsAttempt order, string reason, decimal amount, string? reference)
    {
        await ReviewAsync(new PaymentReview {
            Code = order.Qr?.Description, Id = $"{order.Provider.ToLowerInvariant()}:{order.OrderCode}:{reference}:{reason}", Provider = order.Provider,
            Reference = reference, InvoiceId = order.InvoiceId, AttendanceId = order.AttendanceId,
            Amount = amount, Expected = order.Amount, Reason = reason
        });
        if (order.Status != "PAID")
        {
            order.Status = "REVIEW";
            await SaveAsync(order);
        }
    }

    private static readonly string[] Unresolved = ["PENDING", "CREATING", "APPLYING", "REVIEW", "CASH_READY"];

    private async Task<PayOsAttempt?> ActiveAsync(string scope)
    {
        var unresolved = await Orders.Find(x => x.Scope == scope && Unresolved.Contains(x.Status)).ToListAsync();
        if (unresolved.Count > 1) throw new InvalidOperationException("PAYMENT.REVIEW");
        var old = unresolved.SingleOrDefault();
        if (old == null) return null;
        if (old.Status == "CASH_READY" && old.ExpiresAt <= DateTime.UtcNow)
        {
            old.Status = "CANCELLED";
            await SaveAsync(old);
            return null;
        }
        if (old.Status == "REVIEW" || old.Status == "APPLYING") throw new InvalidOperationException("PAYMENT.REVIEW");
        if (old.Status != "CASH_READY" && (old.ExpiresAt <= DateTime.UtcNow || old.Status == "CREATING"))
        {
            await RefreshAsync(old, cancel: old.ExpiresAt <= DateTime.UtcNow);
            if (old.Status is "EXPIRED" or "CANCELLED") return null;
            if (old.Status is "REVIEW" or "CREATING" || (old.Status == "PENDING" && old.ExpiresAt <= DateTime.UtcNow))
                throw new InvalidOperationException("PAYMENT.REVIEW");
        }
        return old;
    }

    public async Task<string> CancelBookingQrAsync(string attendanceId, long orderCode, string? clientId, string? guestToken)
    {
        var scope = "booking:" + attendanceId;
        await using var gate = await PaymentLock.TakeAsync(_db, scope);
        var attendance = await _bookings.FindAsync(attendanceId)
            ?? throw new UnauthorizedAccessException();
        RequireBookingOwner(attendance, (await _settingsService.GetAsync()).AllowGuestCheckout, clientId, guestToken);
        // A delayed retry from another tab must never cancel a replacement QR.
        var order = await Orders.Find(o => o.Scope == scope && o.OrderCode == orderCode).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("PAYMENT.CHECK_BOOKING");
        await CloseBookingQrAsync(order, attendance);
        return order.Status;
    }

    // Caller holds the booking lock. Keep CheckoutExpiresAt and the seat reservation intact.
    private async Task CloseBookingQrAsync(PayOsAttempt order, Attendance attendance)
    {
        if (order.Provider is not ("PAYOS" or "SEPAY") || order.Purpose is not ("DEPOSIT" or "FULL") ||
            order.AttendanceId != attendance.Id || order.ClientId != attendance.ClientId)
            throw new InvalidOperationException("PAYMENT.CHECK_BOOKING");
        if (order.Status != "PENDING") return;
        if (attendance.Status != "RESERVED" || attendance.PaymentMethod != order.Provider + "_" + order.Purpose)
            throw new InvalidOperationException("PAYMENT.CHECK_BOOKING");
        await RefreshAsync(order, cancel: true);
        if (order.Status is "CANCELLED" or "EXPIRED")
            await _bookings.ClearReservedMethodAsync(attendance);
    }

    public async Task<PayOsLink> PackageAsync(Product product, string clientId, string? channel = null)
    {
        if (product.Type != "PACKAGE" || !product.IsActive || product.HiddenFromOnline || product.BasePrice <= 0)
            throw new InvalidOperationException("PAYMENT.INVALID_PACKAGE");
        var scope = $"package:{clientId}:{product.Id}";
        await using var gate = await PaymentLock.TakeAsync(_db, scope);
        await RequireOnlineAsync(channel);
        var active = await ActiveAsync(scope);
        if (active != null)
        {
            if (active.GatewayMethod != channel) throw new InvalidOperationException("PAYMENT.PENDING");
            return await PresentCheckoutAsync(active);
        }
        var recent = await Orders.Find(x => x.Scope == scope && x.Status == "PAID" &&
            x.PaidAt > DateTime.UtcNow.AddMinutes(-2)).FirstOrDefaultAsync();
        if (recent != null) return Present(recent);
        // A pre-cutover package draft can lack a Stripe session ID. Never silently ask for a second payment.
        if (await _invoices.HasPendingPackageAsync(clientId, product.Id))
            throw new InvalidOperationException("PAYMENT.REVIEW");
        var order = NewOrder(scope, "PACKAGE", clientId, product.BasePrice, DateTime.UtcNow.AddMinutes(15));
        order.GatewayMethod = channel;
        order.ProductId = product.Id;
        order.PackageSnapshot = product;
        return await StartAsync(order);
    }

    private async Task<(Invoice Invoice, decimal Due)> OutstandingAsync(Attendance a)
    {
        if (a.PaymentMethod is not ("SEPAY_DEPOSIT" or "PAYOS_DEPOSIT" or "STRIPE_DEPOSIT") || a.Status is not ("BOOKED" or "CHECKED_IN"))
            throw new InvalidOperationException("PAYMENT.NOT_COLLECTABLE");
        var invoices = await _invoices.ListAsync([a.Id!]);
        if (invoices.Count != 1 || invoices[0].ClientId != a.ClientId || invoices[0].Lines.Count != 1 ||
            invoices[0].Status is not ("PARTIAL" or "PAID"))
            throw new InvalidOperationException("PAYMENT.REVIEW");
        var invoice = invoices[0];
        var payments = await Ledger.Find(p => p.InvoiceId == invoice.Id).ToListAsync();
        var paid = payments.Sum(p => p.AmountPaid);
        if (paid <= 0 || paid > invoice.TotalNet || payments.Any(p => p.AmountPaid < 0 && p.ReversesPaymentId == null) ||
            (invoice.Status == "PAID") != (paid == invoice.TotalNet))
            throw new InvalidOperationException("PAYMENT.REVIEW");
        return (invoice, invoice.TotalNet - paid);
    }

    public async Task<PayOsLink> BalanceAsync(string attendanceId, string? clientId, string? staffId, string method, decimal? expected, long? cashOrderCode = null)
    {
        var cash = method is "PREPARE_CASH" or "CASH";
        var channel = staffId == null ? method switch
        {
            "CARD" => CheckoutChannel.Card,
            "NAPAS" => CheckoutChannel.Napas,
            _ => null
        } : null;
        if ((!cash && channel == null && method != "QR") || (cash && !ObjectId.TryParse(staffId, out _)) ||
            (staffId == null && string.IsNullOrEmpty(clientId))) throw new UnauthorizedAccessException();
        var scope = "booking:" + attendanceId;
        await using var gate = await PaymentLock.TakeAsync(_db, scope);
        var a = await _bookings.FindAsync(attendanceId);
        if (a == null || (staffId == null && a.ClientId != clientId)) throw new UnauthorizedAccessException();

        var active = await ActiveAsync(scope);
        if (active?.Status == "PAID") return Present(active);
        if (method == "CASH" && active?.Status != "CASH_READY")
        {
            // Repeat only a completed cash confirmation from the same collector.
            var prior = await Orders.Find(x => x.Scope == scope && x.Status == "PAID" && x.StaffId == staffId &&
                x.Provider == "CASH" && x.Amount == expected).FirstOrDefaultAsync();
            if (prior == null) throw new InvalidOperationException("PAYMENT.NOT_READY");
            return Present(prior);
        }
        if (active != null && active.Purpose != "BALANCE") throw new InvalidOperationException("PAYMENT.REVIEW");
        if (active?.Status == "CASH_READY" && (staffId == null || staffId != active.StaffId))
            throw new InvalidOperationException("PAYMENT.BUSY");
        var (invoice, due) = await OutstandingAsync(a);
        if (due == 0) return new(0, "PAID", 0, DateTime.UtcNow, null);
        if ((expected != null && expected != due) || (active != null && (active.Amount != due || active.InvoiceId != invoice.Id)))
            throw new InvalidOperationException("PAYMENT.BALANCE_CHANGED");

        // Validate the invoice and amount before cancelling anything. A reopened QR
        // may already have been paid or cancelled at the bank while the UI was closed.
        if (active?.Status == "PENDING")
        {
            if (active.GatewayMethod != channel) throw new InvalidOperationException("PAYMENT.BUSY");
            if (channel != null)
            {
                await RequireOnlineAsync(channel);
                return await PresentCheckoutAsync(active);
            }
            await RefreshAsync(active, cancel: cash);
            if (active.Status == "PAID" || (!cash && active.Status == "PENDING")) return Present(active);
            if (active.Status is not ("CANCELLED" or "EXPIRED")) throw new InvalidOperationException("PAYMENT.REVIEW");
            active = null;
        }
        if (!cash && active == null) await RequireOnlineAsync(channel);
        if (active?.Status == "CASH_READY" && !cash)
        {
            // Reopening alone must never release a cashier's hold. Only the same
            // collector can explicitly abandon this exact unpaid cash attempt.
            if (cashOrderCode == null) return Present(active);
            if (active.OrderCode != cashOrderCode || expected != due)
                throw new InvalidOperationException("PAYMENT.BUSY");
            await RequireOnlineAsync();
            active.Status = "CANCELLED";
            await SaveAsync(active);
            active = null;
        }
        if (method == "CASH")
        {
            if (active?.Status != "CASH_READY" || expected != due ||
                (cashOrderCode != null && cashOrderCode != active.OrderCode))
                throw new InvalidOperationException("PAYMENT.NOT_READY");
            await ApplyAsync(active, "CASH", $"cash:{active.OrderCode}");
            return Present(active);
        }
        if (active != null) return Present(active);
        var order = NewOrder(scope, "BALANCE", a.ClientId, due, DateTime.UtcNow.AddMinutes(cash ? 3 : 15));
        order.GatewayMethod = channel;
        order.AttendanceId = a.Id;
        order.StaffId = staffId;
        order.InvoiceId = invoice.Id!;
        order.Gross = invoice.TotalGross;
        order.Discount = invoice.TotalDiscount;
        order.Fee = invoice.OnlineFeeAmount;
        if (!cash) return await StartAsync(order);
        order.Status = "CASH_READY";
        order.Provider = "CASH";
        await Orders.InsertOneAsync(order);
        return Present(order);
    }

    public async Task<bool> WebhookAsync(JsonElement payload)
    {
        var receipt = await Gateway.VerifyAsync(payload);
        if (receipt == null) return false;
        var found = await Orders.Find(x => x.OrderCode == receipt.OrderCode).FirstOrDefaultAsync();
        if (found == null || found.Provider != "PAYOS")
        {
            // payOS sends a signed sample when registering a URL. No order, no credit.
            await ReviewAsync(new() { Id = $"unknown:{receipt.OrderCode}:{receipt.Reference}", Provider = "PAYOS",
                Amount = receipt.Amount, Reference = receipt.Reference, Reason = "UNKNOWN_ORDER" });
            return true;
        }
        await using var gate = await PaymentLock.TakeAsync(_db, found.Scope);
        var order = await Orders.Find(x => x.OrderCode == found.OrderCode).FirstAsync();
        if (order.Status == "PAID" && order.Reference == receipt.Reference && order.LinkId == receipt.LinkId &&
            order.Amount == receipt.Amount) return true;
        if (order.Status is not ("PENDING" or "CREATING") || (order.LinkId != null && order.LinkId != receipt.LinkId)
            || order.Amount != receipt.Amount)
        {
            await FlagAsync(order, "LATE_DUPLICATE_OR_MISMATCH", receipt.Amount, receipt.Reference);
            return true;
        }
        await RefreshAsync(order, receipt: receipt);
        return true;
    }

    // Caller always holds the scope lock. Even a signed event must correspond to
    // one exact bank transaction. A transient provider error leaves the order pending.
    private async Task RefreshAsync(PayOsAttempt order, bool cancel = false, PayOsReceipt? receipt = null)
    {
        if (order.Provider == "SEPAY")
        {
            if (cancel || order.ExpiresAt <= DateTime.UtcNow)
            {
                order.Status = order.ExpiresAt <= DateTime.UtcNow ? "EXPIRED" : "CANCELLED";
                await SaveAsync(order);
            }
            return;
        }
        var result = await Gateway.LookupAsync(order.OrderCode);
        bool Matches() => result.OrderCode == order.OrderCode && result.Amount == order.Amount &&
            (order.LinkId == null || result.LinkId == order.LinkId);
        if (Matches() && result is { Status: "PENDING", AmountPaid: 0 } && cancel)
        {
            result = await Gateway.LookupAsync(order.OrderCode, cancel: true);
            if (Matches() && result is { Status: "CANCELLED", AmountPaid: 0 })
                result = await Gateway.LookupAsync(order.OrderCode);
        }
        if (!Matches() || (receipt != null && receipt.LinkId != result.LinkId))
        {
            await FlagAsync(order, "ORDER_MISMATCH", result.AmountPaid, receipt?.Reference ?? result.Reference);
            return;
        }
        order.LinkId = result.LinkId;
        if (result is { Status: "PENDING", AmountPaid: 0 } && receipt != null)
            throw new InvalidOperationException("PAYMENT.AWAITING_PROVIDER");
        if (result.Status == "PAID" && result.AmountPaid == order.Amount && !string.IsNullOrWhiteSpace(result.Reference)
            && (receipt == null || receipt.Reference == result.Reference))
        {
            await ApplyAsync(order, "PAYOS", result.Reference);
            return;
        }
        if (receipt == null && result.AmountPaid == 0 && result.Status is "PENDING" or "EXPIRED" or "CANCELLED")
        {
            if (result.Status == "PENDING" && cancel && order.ExpiresAt.AddMinutes(5) < DateTime.UtcNow)
            {
                await FlagAsync(order, "CANCELLATION_UNCONFIRMED", 0, null);
                return;
            }
            if (result.Status == "PENDING" && order.CheckoutUrl == null)
            {
                // POST response was lost. This link has never been delivered. Cancel before another attempt.
                if (!cancel) await RefreshAsync(order, true);
                return;
            }
            order.Status = result.Status;
            await SaveAsync(order);
            return;
        }
        await FlagAsync(order, "UNEXPECTED_TRANSFER", receipt?.Amount ?? result.AmountPaid, receipt?.Reference ?? result.Reference);
    }

    private async Task ApplyAsync(PayOsAttempt order, string provider, string reference)
    {
        order.Reference = reference;
        if (order.ExpiresAt <= DateTime.UtcNow)
        {
            await FlagAsync(order, "EXPIRED_TRANSFER", order.Amount, reference);
            return;
        }
        // A bank reference cannot fund two orders, even under concurrent callbacks.
        var refs = _db.GetCollection<BsonDocument>("PaymentReferences");
        var key = provider + ":" + reference;
        var owner = await refs.FindOneAndUpdateAsync(Builders<BsonDocument>.Filter.Eq("_id", key),
            Builders<BsonDocument>.Update.SetOnInsert("OrderCode", order.OrderCode),
            new FindOneAndUpdateOptions<BsonDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After });
        if (owner["OrderCode"].AsInt64 != order.OrderCode)
        {
            await FlagAsync(order, "REFERENCE_REUSED", order.Amount, reference);
            return;
        }

        order.Status = "APPLYING";
        await SaveAsync(order);
        try
        {
            Attendance? a = null;
            CalendarSession? session = null;
            if (order.AttendanceId != null)
            {
                a = await _bookings.FindOwnedAsync(order.AttendanceId, order.ClientId)
                    ?? throw new InvalidOperationException();
                session = await _bookings.SessionAsync(a.CalendarSessionId);
                if (session == null || session.Status is "CANCELLED" or "BLOCKED") throw new InvalidOperationException();
            }
            if (order.Purpose == "BALANCE")
            {
                var (invoice, due) = await OutstandingAsync(a!);
                if (invoice.Id != order.InvoiceId || due != order.Amount) throw new InvalidOperationException();
            }
            else
            {
                if (a != null)
                {
                    if (session!.Status != "SCHEDULED" || session.StartTime <= DateTime.UtcNow ||
                        session.CurrentBookings < a.Quantity || session.CurrentBookings > session.Capacity ||
                        await _invoices.ExistsAsync(a.Id))
                        throw new InvalidOperationException();
                    var method = provider + "_" + order.Purpose;
                    if (!await _bookings.PromoteAsync(a.Id!, method, order.Quantity, session.Id!,
                        provider == "STRIPE" ? reference : null))
                        throw new InvalidOperationException();
                }
                await _invoiceService.CreateInvoiceAsync(new Invoice
                {
                    Id = order.InvoiceId, ClientId = order.ClientId, PaymentMethod = provider,
                    TotalDiscount = order.Discount, OnlineFeeAmount = order.Fee,
                    Notes = a == null ? $"Online package purchase — {provider}" : $"Online booking ({provider}): {a.BookingReference}",
                    Lines = [new InvoiceLine
                    {
                        ProductId = order.ProductId ?? session?.ClassBlueprintId ?? session!.Id!,
                        PackageSnapshot = order.PackageSnapshot, ProductTypeSnapshot = a == null ? "PACKAGE" : "CLASS",
                        Description = order.PackageSnapshot?.Name ?? session?.ClassName, Quantity = order.Quantity,
                        UnitPrice = order.Gross / order.Quantity, LineDiscount = order.Discount,
                        AttendanceId = a?.Id, CalendarSessionId = session?.Id
                    }]
                });
            }
            await _invoiceService.AddPaymentAsync(order.InvoiceId, new Payment
            {
                Id = order.PaymentId, AmountPaid = order.Amount, PaymentMethod = provider,
                SettlementReference = key, LoggedByUserId = order.StaffId
            });
            if (a != null && order.Purpose != "BALANCE")
            {
                var record = new PaymentRecord
                {
                    Id = order.PaymentId, ClientId = a.ClientId, AttendanceId = a.Id!, Amount = order.Amount,
                    PaymentMethod = provider, PaymentType = order.Purpose, Status = "SUCCEEDED", PaidAt = DateTime.UtcNow
                };
                if (provider == "STRIPE")
                    await _payments.UpdateOneAsync(x => x.Id == order.PaymentId, Builders<PaymentRecord>.Update
                        .Set(x => x.Status, "SUCCEEDED").Set(x => x.PaidAt, record.PaidAt).Set(x => x.StripePaymentIntentId, reference));
                else await _payments.InsertOneAsync(record);
                await GrantBogoCreditIfEligibleAsync(a);
                await ClearWinBackThrottleAsync(a.ClientId);
                FireAndForgetPaymentPush(record, a, provider);
                FireAndForgetBookingPush(a, session!);
                FireAndForgetBookingEmail(a, session!);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Settlement needs reconciliation for {OrderCode}", order.OrderCode);
            await FlagAsync(order, "SETTLEMENT_INCOMPLETE", order.Amount, reference);
            return;
        }
        order.Status = "PAID";
        order.PaidAt = DateTime.UtcNow;
        await SaveAsync(order);
    }

    // Return URLs are untrusted. Only return persisted state for a matching link.
    public async Task<string?> StatusAsync(long orderCode, string linkId)
    {
        var order = await Orders.Find(x => x.OrderCode == orderCode && x.LinkId == linkId).FirstOrDefaultAsync();
        return order?.Status;
    }

    public async Task ReconcileAsync()
    {
        var candidates = await Orders.Find(x => x.Status == "PENDING" || x.Status == "CREATING" || x.Status == "APPLYING").ToListAsync();
        foreach (var candidate in candidates)
        {
            try
            {
                await using var gate = await PaymentLock.TakeAsync(_db, candidate.Scope);
                var order = await Orders.Find(x => x.OrderCode == candidate.OrderCode).FirstAsync();
                if (order.Status == "APPLYING") await FlagAsync(order, "INTERRUPTED", order.Amount, order.Reference);
                else if (order.Status is "PENDING" or "CREATING")
                    await RefreshAsync(order, cancel: order.ExpiresAt <= DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not reconcile order {OrderCode} ({Error})", candidate.OrderCode, ex.GetType().Name);
                if (candidate.ExpiresAt.AddMinutes(5) > DateTime.UtcNow) continue;
                await using var gate = await PaymentLock.TakeAsync(_db, candidate.Scope);
                var current = await Orders.Find(x => x.OrderCode == candidate.OrderCode).FirstAsync();
                if (current.Status is "CREATING" or "PENDING")
                    await FlagAsync(current, "LOOKUP_UNAVAILABLE", 0, current.Reference);
            }
        }
    }
}

internal sealed class PayOsReconciliationWorker(IServiceScopeFactory scopes, ILogger<PayOsReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IPayOsService>().ReconcileAsync();
            }
            catch (Exception ex) { logger.LogError(ex, "payOS reconciliation unavailable"); }
        }
    }
}
