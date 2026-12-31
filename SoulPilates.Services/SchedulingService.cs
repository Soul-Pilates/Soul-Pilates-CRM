using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Exceptions;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using SoulPilates.Infrastructure.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SoulPilates.Services;

public class SchedulingService : ISchedulingService
{
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IMongoCollection<ClassBlueprint> _blueprints;
    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<ClientPackage> _clientPackages;
    private readonly IWalletService _walletService;
    // P4-S02 — Bulk-cancel waitlist entries when admin cancels the whole session.
    private readonly IWaitlistService _waitlistService;
    // P5-PWA — Trigger NoShowRecorded pushes when an admin marks NO_SHOW.
    private readonly INotificationPublisher _notifications;
    // SPM-101 — Customer-facing cancellation emails on admin whole-session cancel.
    private readonly IEmailService _emailService;
    // V2 — Company schedule config for holiday/hours checks during materialisation.
    private readonly ISettingsService _settingsService;
    private readonly IInvoiceService _invoiceService;

    private readonly MongoDbContext _paymentDb;
    private readonly IMongoCollection<Invoice> _invoices;
    private readonly IMongoCollection<Payment> _payments;
    private readonly IMongoCollection<Client> _clients;
    private readonly IMongoCollection<Product> _products;
    private readonly IMongoCollection<CustomerAccount> _accounts;

    public SchedulingService(
        MongoDbContext dbContext,
        IWalletService walletService,
        IWaitlistService waitlistService,
        INotificationPublisher notifications,
        IEmailService emailService,
        ISettingsService settingsService,
        IInvoiceService invoiceService)
    {
        _sessions = dbContext.GetCollection<CalendarSession>("CalendarSessions");
        _attendances = dbContext.GetCollection<Attendance>("Attendances");
        _blueprints = dbContext.GetCollection<ClassBlueprint>("ClassBlueprints");
        _staff = dbContext.GetCollection<Staff>("Staff");
        _clientPackages = dbContext.GetCollection<ClientPackage>("ClientPackages");
        _paymentDb = dbContext;
        _invoices = dbContext.GetCollection<Invoice>("Invoices");
        _payments = dbContext.GetCollection<Payment>("Payments");
        _clients = dbContext.GetCollection<Client>("Clients");
        _products = dbContext.GetCollection<Product>("Products");
        _accounts = dbContext.GetCollection<CustomerAccount>("CustomerAccounts");
        _walletService = walletService;
        _waitlistService = waitlistService;
        _notifications = notifications;
        _emailService = emailService;
        _settingsService = settingsService;
        _invoiceService = invoiceService;
    }

    // ━━ Paginated Class (Session) List ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

    public async Task<PagedResult<ClassListDto>> ListClassesAsync(ClassListQuery query)
    {
        if (query.Page < 1) query.Page = 1;
        if (query.Limit < 1) query.Limit = 25;
        if (query.Limit > 200) query.Limit = 200;

        var fb = Builders<CalendarSession>.Filter;
        var filter = fb.Empty;

        // Exclude pure BLOCK sessions from the classes list (no real class behind them)
        filter &= fb.Ne(s => s.Origin, "BLOCK");

        if (!string.IsNullOrWhiteSpace(query.Status))
            filter &= fb.Eq(s => s.Status, query.Status.ToUpperInvariant());

        if (!string.IsNullOrWhiteSpace(query.Format))
            filter &= fb.Eq(s => s.Format, query.Format.ToUpperInvariant());

        if (!string.IsNullOrWhiteSpace(query.InstructorId))
            filter &= fb.Eq(s => s.InstructorId, query.InstructorId);

        if (!string.IsNullOrWhiteSpace(query.Origin))
            filter &= fb.Eq(s => s.Origin, query.Origin.ToUpperInvariant());

        if (query.DateFrom.HasValue)
            filter &= fb.Gte(s => s.StartTime, query.DateFrom.Value);

        if (query.DateTo.HasValue)
            filter &= fb.Lte(s => s.StartTime, query.DateTo.Value.Date.AddDays(1));

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var regex = new MongoDB.Bson.BsonRegularExpression(query.Search.Trim(), "i");
            filter &= fb.Or(
                fb.Regex(s => s.ClassName, regex),
                fb.Regex(s => s.InstructorName, regex)
            );
        }

        if (query.HasAttendees == true)
            filter &= fb.Gte(s => s.CurrentBookings, 1);

        var totalCount = await _sessions.CountDocumentsAsync(filter);

        var sort = query.Sort?.ToLowerInvariant() switch
        {
            "classname" => query.Order == "asc"
                ? Builders<CalendarSession>.Sort.Ascending(s => s.ClassName)
                : Builders<CalendarSession>.Sort.Descending(s => s.ClassName),
            "status" => query.Order == "asc"
                ? Builders<CalendarSession>.Sort.Ascending(s => s.Status)
                : Builders<CalendarSession>.Sort.Descending(s => s.Status),
            "instructorname" => query.Order == "asc"
                ? Builders<CalendarSession>.Sort.Ascending(s => s.InstructorName)
                : Builders<CalendarSession>.Sort.Descending(s => s.InstructorName),
            "currentbookings" => query.Order == "asc"
                ? Builders<CalendarSession>.Sort.Ascending(s => s.CurrentBookings)
                : Builders<CalendarSession>.Sort.Descending(s => s.CurrentBookings),
            "capacity" => query.Order == "asc"
                ? Builders<CalendarSession>.Sort.Ascending(s => s.Capacity)
                : Builders<CalendarSession>.Sort.Descending(s => s.Capacity),
            _ => query.Order == "asc"
                ? Builders<CalendarSession>.Sort.Ascending(s => s.StartTime)
                : Builders<CalendarSession>.Sort.Descending(s => s.StartTime),
        };

        var sessions = await _sessions.Find(filter)
            .Sort(sort)
            .Skip((query.Page - 1) * query.Limit)
            .Limit(query.Limit)
            .ToListAsync();

        var items = sessions.Select(s => new ClassListDto
        {
            Id = s.Id!,
            ClassName = s.ClassName,
            Format = s.Format,
            DifficultyLevel = s.DifficultyLevel,
            FocusArea = s.FocusArea,
            InstructorId = s.InstructorId,
            InstructorName = s.InstructorName,
            StartTime = s.StartTime,
            EndTime = s.EndTime,
            Status = s.Status,
            Origin = s.Origin,
            Capacity = s.Capacity,
            CurrentBookings = s.CurrentBookings,
            SpotsLeft = Math.Max(0, s.Capacity - s.CurrentBookings),
            IsOverride = s.IsOverride,
            DropInPrice = s.DropInPrice,
            IsPublic = s.IsPublic,
        }).ToList();

        return new PagedResult<ClassListDto>
        {
            Items = items,
            TotalCount = (int)totalCount,
            Page = query.Page,
            PageSize = query.Limit,
            TotalPages = (int)Math.Ceiling((double)totalCount / query.Limit),
        };
    }

    public async Task<ClassDetailDto?> GetClassDetailAsync(string sessionId)
    {
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session is null) return null;

        // Load all confirmed attendances for this session.
        // SPM-79 — exclude RESCHEDULED: a booking moved to another session no longer
        // belongs on this roster. Also exclude RESERVED: those are transient checkout
        // holds (customer reached the payment step but hasn't completed/paid) that
        // auto-expire; showing them as roster "attendees" mislabels an abandoned
        // checkout as a confirmed booking and inflates the "X/Y booked" count.
        var attendances = await _attendances
            .Find(a => a.CalendarSessionId == sessionId
                && a.Status != "CANCELLED"
                && a.Status != "RESCHEDULED"
                && a.Status != "RESERVED")
            .SortBy(a => a.BookedAt)
            .ToListAsync();

        // Reverse-lookup: find any invoices linked to these attendances
        var attIds = attendances.Select(a => a.Id!).ToList();
        var invoiceLinkMap = new Dictionary<string, (string invoiceId, string invoiceNumber)>();
        var invoiceStatusMap = new Dictionary<string, (string status, decimal totalNet)>();
        if (attIds.Count > 0)
        {
            var linkedInvoices = await _invoices.Find(
                Builders<Invoice>.Filter.ElemMatch(
                    i => i.Lines,
                    Builders<InvoiceLine>.Filter.In(l => l.AttendanceId, attIds)
                )
            ).ToListAsync();
            foreach (var inv in linkedInvoices)
            {
                foreach (var line in inv.Lines.Where(l => !string.IsNullOrWhiteSpace(l.AttendanceId)))
                {
                    if (!invoiceLinkMap.ContainsKey(line.AttendanceId!))
                    {
                        invoiceLinkMap[line.AttendanceId!] = (inv.Id!, inv.InvoiceNumber);
                        invoiceStatusMap[line.AttendanceId!] = (inv.Status, inv.TotalNet);
                    }
                }
            }
        }

        // SPM-84 — NEW-client detection. A client is "NEW" when this session is
        // their first-ever non-cancelled attendance at the studio. We resolve the
        // earliest non-cancelled attendance per client across ALL sessions, then
        // flag the roster row whose attendance Id matches that earliest record.
        // FirstVisitDate on the Client entity is only populated by the historical
        // import (not on live bookings), so it is unreliable here — counting
        // attendances is the authoritative source.
        var rosterClientIds = attendances.Select(a => a.ClientId).Distinct().ToList();
        var firstAttendanceIdByClient = new Dictionary<string, string>();
        if (rosterClientIds.Count > 0)
        {
            var clientAttendances = await _attendances
                .Find(a => rosterClientIds.Contains(a.ClientId) && a.Status != "CANCELLED")
                .Project(a => new { a.Id, a.ClientId, a.BookedAt })
                .ToListAsync();

            foreach (var grp in clientAttendances.GroupBy(a => a.ClientId))
            {
                // Earliest by BookedAt, tie-broken by Id for determinism.
                var earliest = grp
                    .OrderBy(a => a.BookedAt)
                    .ThenBy(a => a.Id)
                    .First();
                firstAttendanceIdByClient[grp.Key] = earliest.Id!;
            }
        }

        // GUEST detection — a client with no linked CustomerAccount booked as a
        // guest (guest checkout or admin-created) and never finished creating an
        // account. One IN query resolves the set of roster clients that DO have an
        // account; everyone else on the roster is a guest.
        var accountClientIds = new HashSet<string>();
        if (rosterClientIds.Count > 0)
        {
            var withAccounts = await _accounts
                .Find(a => rosterClientIds.Contains(a.ClientId))
                .Project(a => a.ClientId)
                .ToListAsync();
            foreach (var cid in withAccounts)
                if (!string.IsNullOrEmpty(cid)) accountClientIds.Add(cid);
        }

        var attendeeDtos = attendances.Select(att =>
        {
            var paid = att.AmountPaid ?? 0m;
            var due = att.AmountDueAtStudio ?? 0m;

            // Use linked invoice status as source of truth — Attendance fields
            // may be stale when balance was settled via POS invoice-payment flow.
            if (invoiceStatusMap.TryGetValue(att.Id!, out var invStatus))
            {
                if (invStatus.status == "PAID")
                {
                    paid = invStatus.totalNet;
                    due = 0m;
                }
            }

            string payStatus;
            if (att.IsFreeClass) payStatus = "free";
            else if (att.PaymentMethod == "PACKAGE_CREDIT") payStatus = "package";
            else if (due <= 0) payStatus = "paid";
            else if (paid > 0 && due > 0) payStatus = "partial";
            else payStatus = "unpaid";

            // SPM-85 — roster-wide "missing payment" flag, mirroring the POS rule:
            // free classes and PACKAGE_CREDIT are settled; an outstanding balance
            // (computed "unpaid" or "partial") on an active attendance is unpaid.
            // NO_SHOW / LATE_CANCEL rows are not treated as collectable (CANCELLED
            // is already excluded from this roster query).
            var isActive = att.Status != "NO_SHOW" && att.Status != "LATE_CANCEL";
            var isUnpaid = isActive && (payStatus == "unpaid" || payStatus == "partial");

            // SPM-84 — first-ever non-cancelled attendance for this client.
            var isNew = firstAttendanceIdByClient.TryGetValue(att.ClientId, out var firstId)
                && firstId == att.Id;

            invoiceLinkMap.TryGetValue(att.Id!, out var invLink);

            return new ClassAttendeeDto
            {
                AttendanceId = att.Id!,
                ClientId = att.ClientId,
                ClientName = att.ClientName ?? "Unknown",
                ClientPhone = att.ClientPhone,
                ClientEmail = att.ClientEmail,
                BookingReference = att.BookingReference,
                Status = att.Status,
                BookingSource = att.BookingSource,
                BookedAt = att.BookedAt,
                PaymentMethod = att.PaymentMethod,
                AmountPaid = paid,
                AmountDueAtStudio = due,
                IsFreeClass = att.IsFreeClass,
                CountsTowardsCommission = att.CountsTowardsCommission,
                Quantity = att.Quantity > 0 ? att.Quantity : 1,
                PaymentStatus = payStatus,
                IsNew = isNew,
                IsGuest = !accountClientIds.Contains(att.ClientId),
                IsUnpaid = isUnpaid,
                LinkedInvoiceId = invLink.invoiceId,
                LinkedInvoiceNumber = invLink.invoiceNumber,
                PromoCode = att.PromoCode,
                IsBringAFriend = att.IsBringAFriend,
            };

        }).ToList();

        // SPM-113 — set of attendees that count as PAID for commission display, reusing
        // the roster payStatus computed above (PACKAGE_CREDIT/free/paid/partial are
        // settled; only a true outstanding "unpaid" balance is excluded). Mirrors
        // PayrollService's paid rule so the Financials tab matches actual payroll.
        var paidAttendanceIds = new HashSet<string>(
            attendeeDtos.Where(d => d.PaymentStatus != "unpaid").Select(d => d.AttendanceId));

        // Commission snapshot — load the instructor's current rate sheet
        ClassCommissionSnapshotDto? commissionSnapshot = null;
        if (!string.IsNullOrWhiteSpace(session.InstructorId))
        {
            var instructor = await _staff.Find(s => s.Id == session.InstructorId).FirstOrDefaultAsync();
            if (instructor is not null)
            {
                var isPrivate = session.Capacity == 1 || session.Format == "PRIVATE";
                var countingAttendees = attendances.Count(a =>
                    a.CountsTowardsCommission &&
                    (a.Status == "CHECKED_IN" || a.Status == "BOOKED" || a.Status == "ARRIVED"));

                // People actually in the room: a 2-seat booking is two people, not one row.
                // (countingAttendees stays row-based because the flat per-head formula below
                // mirrors PayrollService, which multiplies by attendance rows.)
                var countingSeats = attendances
                    .Where(a => a.CountsTowardsCommission &&
                                (a.Status == "CHECKED_IN" || a.Status == "BOOKED" || a.Status == "ARRIVED"))
                    .Sum(a => Math.Max(1, a.Quantity));

                decimal flatRate = 0m, perHeadBonus = 0m, total = 0m;
                decimal classRevenue = 0m, commissionRate = 0m, commissionEarned = 0m;
                int monthClassCount = 0;

                // ── Imported historical classes ──
                // The spreadsheet already carries the real per-class revenue and
                // commission (discounts + package fractional value + the manually
                // negotiated monthly rate). Use those verbatim instead of the
                // drop-in-price recompute below.
                var importedAtts = attendances
                    .Where(a => a.ImportedCommissionAmount.HasValue || a.ImportedClassRevenue.HasValue)
                    .ToList();
                if (importedAtts.Count > 0)
                {
                    classRevenue = importedAtts.Sum(a => a.ImportedClassRevenue ?? 0m);
                    commissionEarned = importedAtts.Sum(a => a.ImportedCommissionAmount ?? 0m);
                    total = commissionEarned;
                    commissionRate = classRevenue > 0m ? commissionEarned / classRevenue : 0m;
                }
                else if (instructor.CommissionModel == "FIXED_HEADCOUNT")
                {
                    // SPM-115 — head-count payout. Resolve the same way payroll does
                    // (PayrollService.AggregateInstructorAsync → ResolveHeadcountPayout):
                    // the ladder is per SEAT, so a group booking of N seats
                    // (att.Quantity == N) counts as N students. Only attendees that
                    // arrived AND count towards commission feed the ladder. We reuse
                    // the public live-Staff resolver so the ladder math is not
                    // duplicated here.
                    var seatHeadcount = attendances
                        .Where(a => a.CountsTowardsCommission &&
                                    (a.Status == "CHECKED_IN" || a.Status == "ARRIVED") &&
                                    paidAttendanceIds.Contains(a.Id!)) // SPM-113: paid arrivals only
                        .Sum(a => Math.Max(1, a.Quantity));

                    // flatRate / perHeadBonus stay 0 for this model — the entire
                    // payout comes from the head-count ladder.
                    total = PayrollService.ResolveHeadcountPayout(instructor, seatHeadcount, isPrivate);
                }
                else if (instructor.CommissionModel == "PERCENTAGE_TIERED")
                {
                    // Count how many classes this instructor has with ≥1 arrived attendee
                    // in the same month, up to and including this class.
                    var monthStart = new DateTime(session.StartTime.Year, session.StartTime.Month, 1, 0, 0, 0, DateTimeKind.Utc);
                    var monthEnd = monthStart.AddMonths(1).AddTicks(-1);

                    var monthSessions = await _sessions.Find(s =>
                        s.InstructorId == session.InstructorId
                        && s.StartTime >= monthStart
                        && s.StartTime <= session.StartTime // up to and including this class
                        && s.Status != "CANCELLED"
                        && s.Status != "BLOCKED"
                        && s.Origin != "BLOCK"
                    ).ToListAsync();

                    // SPM-113 — a month-session only advances the tier count if it has
                    // >=1 PAID attendee (matches PayrollService's paid rule). Cheap
                    // in-memory paid check on attendance fields only — no per-session
                    // invoice query, so the class-detail load stays light.
                    static bool CountsAsPaid(Attendance a) =>
                        a.PaymentMethod == "PACKAGE_CREDIT"
                        || a.IsFreeClass
                        || (a.AmountPaid ?? 0m) > 0m
                        || (a.AmountDueAtStudio ?? 0m) <= 0m;

                    foreach (var ms in monthSessions)
                    {
                        // A class only counts toward the instructor's class total once
                        // someone actually CHECKED IN (arrived). Classes with only
                        // BOOKED (not-yet-arrived) attendees, or none at all, don't count.
                        var msAttendances = await _attendances
                            .Find(a => a.CalendarSessionId == ms.Id
                                    && (a.Status == "CHECKED_IN" || a.Status == "ARRIVED"))
                            .ToListAsync();
                        if (msAttendances.Any(CountsAsPaid)) monthClassCount++;
                    }

                    // Resolve the tier for this class count
                    commissionRate = PayrollService.ResolvePrivateCommissionRate(instructor, monthClassCount);

                    // Compute revenue for this specific class from arrived/checked-in attendees
                    var arrivedForRevenue = attendances.Where(a =>
                        a.CountsTowardsCommission &&
                        (a.Status == "CHECKED_IN" || a.Status == "ARRIVED")).ToList();

                    foreach (var att in arrivedForRevenue)
                    {
                        var qty = Math.Max(1, att.Quantity);

                        // Commission base (studio rule, mirrors PayrollService.ResolveAttendeeRevenueAsync):
                        //  • package redemption → the package's per-class rate (price ÷ credits), NOT drop-in
                        //  • actually paid → what they paid (a genuine full-price drop-in stays drop-in)
                        //  • unpaid but the client holds an active package for this format → package rate
                        //  • otherwise → drop-in
                        decimal revBase = (session.DropInPrice ?? 0m) * qty;

                        if (att.PaymentMethod == "PACKAGE_CREDIT")
                        {
                            if (!string.IsNullOrEmpty(att.PackageInstanceId))
                            {
                                var pkg = await _clientPackages
                                    .Find(p => p.Id == att.PackageInstanceId)
                                    .FirstOrDefaultAsync();
                                if (pkg is not null && pkg.FractionalValuePerClass > 0m)
                                    // One Duo credit already covers the whole 2-person class.
                                    revBase = pkg.FractionalValuePerClass * (pkg.Format == "DUO" ? 1 : qty);
                            }
                        }
                        else
                        {
                            // Look up invoice for monetary-payment attendees
                            var linkedInv = await _invoices.Find(
                                Builders<Invoice>.Filter.ElemMatch(
                                    i => i.Lines,
                                    Builders<InvoiceLine>.Filter.Eq(l => l.AttendanceId, att.Id)
                                )
                            ).FirstOrDefaultAsync();

                            // The "VAT (online only)" surcharge is a pass-through fee,
                            // never commissionable. It lives on Invoice.OnlineFeeAmount
                            // (outside the lines), so the per-line total is already
                            // fee-free; the whole-invoice / AmountPaid fallbacks must
                            // strip this attendee's apportioned share of it.
                            decimal onlineFeeShare = 0m;
                            if (linkedInv is not null && linkedInv.OnlineFeeAmount > 0m)
                            {
                                var lineSub = linkedInv.Lines.Sum(l => l.UnitPrice * l.Quantity - l.LineDiscount);
                                var myLine = linkedInv.Lines.FirstOrDefault(l => l.AttendanceId == att.Id);
                                var myLineTotal = myLine is not null ? (myLine.UnitPrice * myLine.Quantity - myLine.LineDiscount) : 0m;
                                onlineFeeShare = (lineSub > 0m && myLineTotal > 0m)
                                    ? linkedInv.OnlineFeeAmount * (myLineTotal / lineSub)
                                    : linkedInv.OnlineFeeAmount;
                            }

                            var paidResolved = false;
                            if (linkedInv is not null && linkedInv.Status == "PAID")
                            {
                                var line = linkedInv.Lines.FirstOrDefault(l => l.AttendanceId == att.Id);
                                if (line is not null)
                                {
                                    var lineTotal = line.UnitPrice * line.Quantity - line.LineDiscount;
                                    if (lineTotal > 0m) { revBase = lineTotal; paidResolved = true; }
                                }
                                else
                                {
                                    var netExFee = linkedInv.TotalNet - linkedInv.OnlineFeeAmount;
                                    if (netExFee > 0m) { revBase = netExFee; paidResolved = true; }
                                }
                            }
                            else if ((att.AmountPaid ?? 0m) > 0m)
                            {
                                revBase = Math.Max(0m, (att.AmountPaid ?? 0m) - onlineFeeShare); paidResolved = true;
                            }

                            // Not paid a monetary amount, but the client is a package
                            // member for this format → the class draws from the package.
                            if (!paidResolved && !string.IsNullOrEmpty(session.Format))
                            {
                                var memberPkg = await _clientPackages
                                    .Find(p => p.ClientId == att.ClientId
                                               && p.Format == session.Format
                                               && p.FractionalValuePerClass > 0m
                                               && (p.Status == "ACTIVE" || p.Status == "LOW_BALANCE"))
                                    .FirstOrDefaultAsync();
                                if (memberPkg is not null)
                                    revBase = memberPkg.FractionalValuePerClass * (memberPkg.Format == "DUO" ? 1 : qty);
                            }
                        }

                        // Apply referral discount
                        var discountPct = att.ReferralDiscountPct.HasValue
                            ? Math.Clamp(att.ReferralDiscountPct.Value, 0m, 1m)
                            : 0m;
                        var seatRev = revBase * (1m - discountPct);
                        // Booking-page promo (e.g. bring-a-friend one free seat) nets
                        // the discount off recorded revenue so commission follows real intake.
                        if (att.PromoDiscountAmount is > 0m)
                            seatRev = Math.Max(0m, seatRev - att.PromoDiscountAmount.Value);
                        classRevenue += seatRev;
                    }

                    commissionEarned = classRevenue * commissionRate;
                    total = commissionEarned;
                }
                else if (!isPrivate)
                {
                    // Non-tiered group class: flat rate + per-head
                    flatRate = instructor.GroupFlatRatePerClass;
                    perHeadBonus = instructor.GroupRatePerHead * countingAttendees;
                    total = flatRate + perHeadBonus;
                }
                // Note: private commission for non-tiered requires knowing cumulative monthly revenue
                // which is payroll-run territory — we only show group/tiered commission inline here.

                commissionSnapshot = new ClassCommissionSnapshotDto
                {
                    InstructorId = instructor.Id!,
                    InstructorName = instructor.Name,
                    CommissionModel = instructor.CommissionModel,
                    FlatRateEarned = flatRate,
                    PerHeadEarned = perHeadBonus,
                    TotalEstimated = total,
                    AttendeeCount = countingSeats,
                    IsEstimate = session.Status != "COMPLETED",
                    ClassRevenue = classRevenue,
                    CommissionRate = commissionRate,
                    MonthClassCount = monthClassCount,
                    CommissionEarned = commissionEarned,
                };
            }
        }

        return new ClassDetailDto
        {
            Id = session.Id!,
            ClassName = session.ClassName,
            Format = session.Format,
            DifficultyLevel = session.DifficultyLevel,
            FocusArea = session.FocusArea,
            EquipmentType = session.EquipmentType,
            InstructorId = session.InstructorId,
            InstructorName = session.InstructorName,
            InstructorPhotoUrl = session.InstructorPhotoUrl,
            StartTime = session.StartTime,
            EndTime = session.EndTime,
            Status = session.Status,
            Origin = session.Origin,
            IsOverride = session.IsOverride,
            OverrideNote = session.OverrideNote,
            IsPublic = session.IsPublic,
            Capacity = session.Capacity,
            // Admin roster shows CONFIRMED bookings only (RESERVED checkout holds are
            // excluded from the attendee query above), so the "X/Y booked" count and
            // spots-left must be derived from the visible attendees — not the session's
            // CurrentBookings field, which includes transient reservation holds.
            CurrentBookings = attendeeDtos.Sum(d => d.Quantity > 0 ? d.Quantity : 1),
            SpotsLeft = Math.Max(0, session.Capacity - attendeeDtos.Sum(d => d.Quantity > 0 ? d.Quantity : 1)),
            DropInPrice = session.DropInPrice,
            IsFreelance = session.IsFreelance,
            FreelanceHeadcount = session.FreelanceHeadcount,
            ClassBlueprintId = session.ClassBlueprintId,
            Tags = session.Tags,
            Attendees = attendeeDtos,
            CommissionSnapshot = commissionSnapshot,
            CommissionOverride = session.CommissionOverride,
        };
    }

    // ━━ Paginated Booking List ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

    public async Task<PagedResult<BookingListDto>> ListBookingsAsync(BookingListQuery query)
    {
        if (query.Page < 1) query.Page = 1;
        if (query.Limit < 1) query.Limit = 25;
        if (query.Limit > 100) query.Limit = 100;

        var fb = Builders<Attendance>.Filter;
        var filter = fb.Empty;

        if (!string.IsNullOrWhiteSpace(query.Status))
            filter &= fb.Eq(a => a.Status, query.Status.ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(query.PaymentMethod))
            filter &= fb.Eq(a => a.PaymentMethod, query.PaymentMethod);
        if (!string.IsNullOrWhiteSpace(query.ClientId))
            filter &= fb.Eq(a => a.ClientId, query.ClientId);
        if (!string.IsNullOrWhiteSpace(query.SessionId))
            filter &= fb.Eq(a => a.CalendarSessionId, query.SessionId);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim();
            var regex = new MongoDB.Bson.BsonRegularExpression(s, "i");
            var searchOr = new List<FilterDefinition<Attendance>>
            {
                fb.Regex(a => a.ClientName, regex),
                fb.Regex(a => a.BookingReference, regex),
            };
            // The invoices page deep-links here with the raw attendance id (a 24-char
            // ObjectId). Match it exactly when the search term parses as one, so those
            // "View booking" links resolve instead of showing "no bookings found".
            if (MongoDB.Bson.ObjectId.TryParse(s, out _))
                searchOr.Add(fb.Eq(a => a.Id, s));
            filter &= fb.Or(searchOr);
        }

        // Date range filters on BookedAt as a proxy
        if (query.DateFrom.HasValue && string.IsNullOrWhiteSpace(query.SessionId))
            filter &= fb.Gte(a => a.BookedAt, query.DateFrom.Value);
        if (query.DateTo.HasValue && string.IsNullOrWhiteSpace(query.SessionId))
            filter &= fb.Lte(a => a.BookedAt, query.DateTo.Value.Date.AddDays(1));

        // ── Push Format & Instructor filters upstream via session pre-query ──
        if (!string.IsNullOrWhiteSpace(query.Format) || !string.IsNullOrWhiteSpace(query.InstructorId))
        {
            var sf = Builders<CalendarSession>.Filter.Empty;
            if (!string.IsNullOrWhiteSpace(query.Format))
                sf &= Builders<CalendarSession>.Filter.Eq(s => s.Format, query.Format.ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(query.InstructorId))
                sf &= Builders<CalendarSession>.Filter.Eq(s => s.InstructorId, query.InstructorId);

            var matchingSessionIds = await _sessions.Find(sf)
                .Project(s => s.Id)
                .ToListAsync();

            if (matchingSessionIds.Count == 0)
                return new PagedResult<BookingListDto> { Items = new(), TotalCount = 0, Page = query.Page, PageSize = query.Limit, TotalPages = 0 };

            filter &= fb.In(a => a.CalendarSessionId, matchingSessionIds!);
        }

        // ── Push PaymentStatus filter upstream where possible ──
        if (!string.IsNullOrWhiteSpace(query.PaymentStatus))
        {
            var ps = query.PaymentStatus.ToLowerInvariant();
            if (ps == "free")
                filter &= fb.Eq(a => a.IsFreeClass, true);
            else if (ps == "paid")
                filter &= fb.Or(
                    fb.Eq(a => a.PaymentMethod, "PACKAGE_CREDIT"),
                    fb.And(fb.Gt(a => a.AmountPaid, 0m), fb.Lte(a => a.AmountDueAtStudio, 0m))
                );
            else if (ps == "partial")
                filter &= fb.And(fb.Gt(a => a.AmountPaid, 0m), fb.Gt(a => a.AmountDueAtStudio, 0m));
            else if (ps == "unpaid")
                filter &= fb.And(
                    fb.Eq(a => a.IsFreeClass, false),
                    fb.Ne(a => a.PaymentMethod, "PACKAGE_CREDIT"),
                    fb.Or(fb.Eq(a => a.AmountPaid, (decimal?)null), fb.Eq(a => a.AmountPaid, 0m))
                );
        }

        var totalCount = await _attendances.CountDocumentsAsync(filter);

        var sort = query.Sort?.ToLowerInvariant() switch
        {
            "status" => query.Order == "asc"
                ? Builders<Attendance>.Sort.Ascending(a => a.Status)
                : Builders<Attendance>.Sort.Descending(a => a.Status),
            "clientname" => query.Order == "asc"
                ? Builders<Attendance>.Sort.Ascending(a => a.ClientName)
                : Builders<Attendance>.Sort.Descending(a => a.ClientName),
            _ => query.Order == "asc"
                ? Builders<Attendance>.Sort.Ascending(a => a.BookedAt)
                : Builders<Attendance>.Sort.Descending(a => a.BookedAt),
        };

        var attendances = await _attendances.Find(filter)
            .Sort(sort)
            .Skip((query.Page - 1) * query.Limit)
            .Limit(query.Limit)
            .ToListAsync();

        if (attendances.Count == 0)
            return new PagedResult<BookingListDto>
            {
                Items = new(),
                TotalCount = (int)totalCount,
                Page = query.Page,
                PageSize = query.Limit,
                TotalPages = (int)Math.Ceiling((double)totalCount / query.Limit),
            };

        // Batch-resolve sessions
        var sessionIds = attendances.Where(a => !string.IsNullOrWhiteSpace(a.CalendarSessionId))
            .Select(a => a.CalendarSessionId!).Distinct().ToList();
        var sessionMap = sessionIds.Count == 0
            ? new Dictionary<string, CalendarSession>()
            : (await _sessions.Find(Builders<CalendarSession>.Filter.In(s => s.Id, sessionIds)).ToListAsync())
                .ToDictionary(s => s.Id!, s => s);

        // Reverse-lookup: find any invoices linked to these attendances
        var attIds = attendances.Select(a => a.Id!).ToList();
        var linkedInvoices = await _invoices.Find(
            Builders<Invoice>.Filter.ElemMatch(
                i => i.Lines,
                Builders<InvoiceLine>.Filter.In(l => l.AttendanceId, attIds)
            )
        ).ToListAsync();
        var invoiceLinkMap = new Dictionary<string, (string invoiceId, string invoiceNumber)>();
        var invoiceStatusMap = new Dictionary<string, (string status, decimal totalNet)>();
        foreach (var inv in linkedInvoices)
        {
            foreach (var line in inv.Lines.Where(l => !string.IsNullOrWhiteSpace(l.AttendanceId)))
            {
                if (!invoiceLinkMap.ContainsKey(line.AttendanceId!))
                {
                    invoiceLinkMap[line.AttendanceId!] = (inv.Id!, inv.InvoiceNumber);
                    invoiceStatusMap[line.AttendanceId!] = (inv.Status, inv.TotalNet);
                }
            }
        }

        var items = attendances.Select(att =>
        {
            CalendarSession? sess = null;
            if (!string.IsNullOrWhiteSpace(att.CalendarSessionId))
                sessionMap.TryGetValue(att.CalendarSessionId, out sess);

            var paid = att.AmountPaid ?? 0m;
            var due = att.AmountDueAtStudio ?? 0m;

            // When a linked invoice exists, use its status as the source of truth.
            // The Attendance fields may be stale if the remaining balance was
            // settled via POS invoice-payment flow (which updates the Invoice but
            // may not have synced back to Attendance for legacy records).
            if (invoiceStatusMap.TryGetValue(att.Id!, out var invStatus))
            {
                if (invStatus.status == "PAID")
                {
                    paid = invStatus.totalNet;
                    due = 0m;
                }
            }

            string payStatus;
            if (att.IsFreeClass) payStatus = "free";
            else if (att.PaymentMethod == "PACKAGE_CREDIT") payStatus = "paid";
            else if (due <= 0) payStatus = "paid";
            else if (paid > 0 && due > 0) payStatus = "partial";
            else payStatus = "unpaid";

            invoiceLinkMap.TryGetValue(att.Id!, out var invLink);

            return new BookingListDto
            {
                AttendanceId = att.Id!,
                CalendarSessionId = att.CalendarSessionId,
                ClientId = att.ClientId,
                ClientName = att.ClientName ?? "Unknown",
                ClientPhone = att.ClientPhone,
                BookingReference = att.BookingReference,
                BookedAt = att.BookedAt,
                Status = att.Status,
                BookingSource = att.BookingSource,
                MarketingSource = att.MarketingSource,
                PromoCode = att.PromoCode,
                IsBringAFriend = att.IsBringAFriend,
                SessionStartTime = sess?.StartTime,
                ClassName = sess?.ClassName,
                Format = sess?.Format,
                InstructorName = sess?.InstructorName,
                InstructorId = sess?.InstructorId,
                Quantity = Math.Max(1, att.Quantity),
                PaymentMethod = att.PaymentMethod,
                AmountPaid = paid,
                AmountDueAtStudio = due,
                IsFreeClass = att.IsFreeClass,
                PaymentStatus = payStatus,
                LinkedInvoiceId = invLink.invoiceId,
                LinkedInvoiceNumber = invLink.invoiceNumber,
            };
        }).ToList();

        return new PagedResult<BookingListDto>
        {
            Items = items,
            TotalCount = (int)totalCount,
            Page = query.Page,
            PageSize = query.Limit,
            TotalPages = (int)Math.Ceiling((double)totalCount / query.Limit),
        };
    }

    // ── Existing Methods ───────────────────────────────────────

    public async Task<IEnumerable<CalendarSession>> GetSessionsAsync(DateTime start, DateTime end)
    {
        var filter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Gte(s => s.StartTime, start),
            Builders<CalendarSession>.Filter.Lte(s => s.EndTime, end)
        );
        return await _sessions.Find(filter).SortBy(s => s.StartTime).ToListAsync();
    }

    public async Task<CalendarSession> CreateSessionAsync(CalendarSession session)
    {
        await PopulateFreelanceSessionMetadataAsync(session);
        // SPM-70 — reject a class that would overlap an existing block.
        await EnsureNoBlockConflictForClassAsync(session);
        await _sessions.InsertOneAsync(session);
        return session;
    }

    public async Task<Attendance> BookClientAsync(string sessionId, string clientId, string? packageInstanceId)
    {
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null) throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Session not found");
        
        // P4-S02 — Typed business exception so the frontend can branch on the
        // code and render the "Join waitlist" CTA instead of a generic toast.
        if (session.CurrentBookings >= session.Capacity)
            throw new BusinessRuleException("BOOKING.CAPACITY_REACHED", "Class is at full capacity.");

        var existing = await _attendances.Find(a => a.CalendarSessionId == sessionId && a.ClientId == clientId && a.Status != "CANCELLED" && a.Status != "LATE_CANCEL" && a.Status != "RESCHEDULED").FirstOrDefaultAsync();
        if (existing != null) throw new BusinessRuleException("BOOKING.ALREADY_BOOKED", "Client already booked for this session.");

        var attendance = new Attendance
        {
            CalendarSessionId = sessionId,
            ClientId = clientId,
            PackageInstanceId = packageInstanceId,
            Status = "BOOKED",
            BookedAt = DateTime.UtcNow,
            BookingReference = GenerateBookingReference(),
            BookingSource = "ADMIN"
        };
        // Atomically claim the seat before persisting so concurrent books can't overbook.
        if (!await TryClaimSessionCapacityAsync(sessionId, 1))
            throw new BusinessRuleException("BOOKING.CAPACITY_REACHED", "Class is at full capacity.");
        try
        {
            await _attendances.InsertOneAsync(attendance);
        }
        catch
        {
            await ReleaseSessionCapacityAsync(sessionId, 1);
            throw;
        }

        // P5-PWA — staff booked a client in (credit book); notify like any booking.
        FireAndForgetManualBookingPush(attendance, session);
        // Manual booking confirmation email (board: "Manual booking confirmation email").
        FireAndForgetManualBookingEmail(attendance, session);

        return attendance;
    }

    public async Task<bool> CheckInClientAsync(string attendanceId)
    {
        var update = Builders<Attendance>.Update.Set(a => a.Status, "CHECKED_IN");
        var result = await _attendances.UpdateOneAsync(a => a.Id == attendanceId, update);
        return result.ModifiedCount > 0;
    }

    public async Task<IEnumerable<Attendance>> GetBookingsForSessionAsync(string sessionId)
    {
        return await _attendances.Find(a => a.CalendarSessionId == sessionId && a.Status != "CANCELLED")
            .SortBy(a => a.BookedAt)
            .ToListAsync();
    }

    public async Task<IEnumerable<SessionRosterDto>> GetSessionRosterAsync(string sessionId)
    {
        var attendances = await _attendances
            .Find(a => a.CalendarSessionId == sessionId && a.Status != "CANCELLED")
            .SortBy(a => a.BookedAt)
            .ToListAsync();
        if (attendances.Count == 0) return new List<SessionRosterDto>();

        // Invoice reconciliation — Attendance payment fields can be stale when the
        // balance was settled through the POS invoice-payment flow, so a PAID
        // linked invoice is the source of truth (mirrors GetSessionBookings above).
        var attIds = attendances.Select(a => a.Id!).ToList();
        var invoiceStatusMap = new Dictionary<string, (string status, decimal totalNet)>();
        var linkedInvoices = await _invoices.Find(
            Builders<Invoice>.Filter.ElemMatch(i => i.Lines,
                Builders<InvoiceLine>.Filter.In(l => l.AttendanceId, attIds))
        ).ToListAsync();
        foreach (var inv in linkedInvoices)
            foreach (var line in inv.Lines.Where(l => !string.IsNullOrWhiteSpace(l.AttendanceId)))
                if (!invoiceStatusMap.ContainsKey(line.AttendanceId!))
                    invoiceStatusMap[line.AttendanceId!] = (inv.Status, inv.TotalNet);

        return attendances.Select(att =>
        {
            var paid = att.AmountPaid ?? 0m;
            var due = att.AmountDueAtStudio ?? 0m;
            if (invoiceStatusMap.TryGetValue(att.Id!, out var invStatus) && invStatus.status == "PAID")
            {
                paid = invStatus.totalNet;
                due = 0m;
            }

            string payStatus;
            if (att.IsFreeClass) payStatus = "free";
            else if (att.PaymentMethod == "PACKAGE_CREDIT") payStatus = "package";
            else if (due <= 0) payStatus = "paid";
            else if (paid > 0 && due > 0) payStatus = "partial";
            else payStatus = "unpaid";

            // Only an ACTIVE attendee with an outstanding balance still owes; free
            // and PACKAGE_CREDIT are settled, and NO_SHOW / LATE_CANCEL aren't
            // collectable (CANCELLED is already excluded from the roster query).
            var isActive = att.Status != "NO_SHOW" && att.Status != "LATE_CANCEL";
            var stillOwes = isActive && (payStatus == "unpaid" || payStatus == "partial");

            return new SessionRosterDto
            {
                Id = att.Id!,
                ClientId = att.ClientId,
                ClientName = att.ClientName,
                ClientPhone = att.ClientPhone,
                Status = att.Status,
                Quantity = att.Quantity,
                BookingSource = att.BookingSource,
                PaymentStatus = payStatus,
                StillOwes = stillOwes,
            };
        }).ToList();
    }

    /// <summary>
    /// Hard-removes a single attendee from a class (for booking mistakes). Refunds
    /// any package credit that was consumed, deletes the attendance row entirely,
    /// and frees the seat(s) on the session. Unlike a CANCELLED status this leaves
    /// no lingering row on the roster.
    /// </summary>
    public async Task<bool> RemoveAttendanceAsync(string attendanceId)
    {
        await using var gate = await PaymentLock.TakeAsync(_paymentDb, "booking:" + attendanceId);
        await PaymentLock.EnsureMovableAsync(_paymentDb, attendanceId);
        var att = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync();
        if (att is null) return false;

        if (att.PaymentMethod is "PAYOS_DEPOSIT" or "PAYOS_FULL" or "SEPAY_DEPOSIT" or "SEPAY_FULL" or "STRIPE_DEPOSIT" or "STRIPE_FULL" && att.AmountPaid > 0)
            throw new BusinessRuleException("PAYMENT.ONLINE_BOOKING", "Cancel and reconcile paid bookings before removal.");
        // Refund any consumed package credit — ledger-driven, with the legacy
        // PackageInstanceId fallback (mirrors the session-cancel refund path).
        //
        // The legacy fallback ALSO requires PaymentMethod == PACKAGE_CREDIT, not
        // just a non-null PackageInstanceId. A RESERVED-but-never-confirmed
        // booking has PackageInstanceId auto-matched purely as a UI hint
        // (BookingController.ReserveSpot) but PaymentMethod is never set until
        // CreateIntentAsync actually deducts a credit — so "no ledger trail" no
        // longer implies "this is a legacy pre-ledger row that really was paid."
        // Without this guard, reserving a class you have a package for and
        // cancelling before ever paying phantom-refunds a real credit.
        var (refunded, hasLedgerTrail) = await _walletService.RefundCreditByAttendanceWithTrailAsync(att.Id!);
        if (!refunded && !hasLedgerTrail && !string.IsNullOrEmpty(att.PackageInstanceId)
            && string.Equals(att.PaymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase))
            await _walletService.RefundCreditAsync(
                att.PackageInstanceId, att.RescheduledFromAttendanceId ?? att.Id!);

        // Delete the row and free the seat(s).
        await _attendances.DeleteOneAsync(a => a.Id == attendanceId);
        if (!string.IsNullOrWhiteSpace(att.CalendarSessionId))
        {
            var seats = att.Quantity <= 0 ? 1 : att.Quantity;
            await _sessions.UpdateOneAsync(
                s => s.Id == att.CalendarSessionId,
                Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -seats));
            // Never let the counter go negative.
            await _sessions.UpdateOneAsync(
                s => s.Id == att.CalendarSessionId && s.CurrentBookings < 0,
                Builders<CalendarSession>.Update.Set(s => s.CurrentBookings, 0));
            // SPM-98 — if this was a duo PRIVATE whose Capacity was bumped 1→2 and no
            // active seats remain, restore Capacity to 1 so the freed 1-on-1 slot
            // can't later be double-booked by two unrelated single bookers.
            await RestorePrivateCapacityIfEmptyAsync(att.CalendarSessionId);
        }
        return true;
    }

    public async Task<bool> UpdateAttendanceStatusAsync(string attendanceId, string status)
    {
        await using var gate = await PaymentLock.TakeAsync(_paymentDb, "booking:" + attendanceId);
        if (status is not ("BOOKED" or "CHECKED_IN")) await PaymentLock.EnsureMovableAsync(_paymentDb, attendanceId);
        var update = Builders<Attendance>.Update.Set(a => a.Status, status);
        var result = await _attendances.UpdateOneAsync(a => a.Id == attendanceId && a.Status != "RESERVED", update);
        if (result.ModifiedCount == 0) return false;

        // ── P5-PWA — push the instructor when a customer no-shows. ─────────────
        // Fire-and-forget so a Mongo/staff lookup hiccup can't fail the
        // primary status update from the admin's perspective.
        if (string.Equals(status, "NO_SHOW", StringComparison.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var att = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync();
                    if (att is null || string.IsNullOrWhiteSpace(att.CalendarSessionId)) return;
                    var session = await _sessions.Find(s => s.Id == att.CalendarSessionId).FirstOrDefaultAsync();
                    if (session is null) return;
                    var instructor = await _staff.Find(s => s.Id == session.InstructorId).FirstOrDefaultAsync();
                    if (instructor is null || string.IsNullOrWhiteSpace(instructor.UserId)) return;

                    var payload = new PushPayload
                    {
                        Title = "\ud83d\udc41\ufe0f No-show recorded",
                        Body  = $"{att.ClientName ?? "A booked client"} didn't check in for {session.ClassName} \u00b7 {StudioTime.Local(session.StartTime):ddd HH:mm}",
                        Icon  = "/icons/icon-192.png",
                        Badge = "/icons/icon-192.png",
                        Url   = $"/admin/calendar?session={session.Id}",
                        Tag   = $"noshow-{attendanceId}",
                    };
                    await _notifications.PublishAsync(instructor.UserId, NotificationCategory.NoShow, payload);
                }
                catch
                {
                    // Swallow — the publisher already logs internal failures;
                    // this outer catch is for the lookup chain itself.
                }
            });
        }

        // ── PAY_AT_STUDIO invoice creation on check-in/arrival ────────────────
        // When a PAY_AT_STUDIO booking is marked as CHECKED_IN (arrived at studio)
        // create an UNPAID invoice if one doesn't already exist. This ensures
        // the front-desk can see the outstanding balance in the invoices table.
        if (string.Equals(status, "CHECKED_IN", StringComparison.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var att = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync();
                    if (att is null) return;
                    // Only auto-generate invoice for PAY_AT_STUDIO that hasn't been invoiced yet
                    if (att.PaymentMethod != "PAY_AT_STUDIO") return;
                    if (att.IsFreeClass) return;

                    // Check if invoice already exists for this attendance
                    var existingInvoice = await _invoices.Find(
                        Builders<Invoice>.Filter.ElemMatch(
                            i => i.Lines,
                            Builders<InvoiceLine>.Filter.Eq(l => l.AttendanceId, attendanceId)
                        )
                    ).FirstOrDefaultAsync();
                    if (existingInvoice != null) return;

                    // Resolve session for pricing
                    if (string.IsNullOrWhiteSpace(att.CalendarSessionId)) return;
                    var session = await _sessions.Find(s => s.Id == att.CalendarSessionId).FirstOrDefaultAsync();
                    if (session is null) return;

                    var sessionFee = session.DropInPrice ?? 0m;
                    if (sessionFee <= 0) return;

                    var quantity = Math.Max(1, att.Quantity);
                    var invoice = new Invoice
                    {
                        ClientId = att.ClientId,
                        TotalDiscount = 0m,
                        TotalTax = 0m,
                        IssueDate = DateTime.UtcNow,
                        Notes = $"Pay at studio: {session.ClassName} on {StudioTime.Local(session.StartTime):yyyy-MM-dd HH:mm}",
                        Lines = new List<InvoiceLine>
                        {
                            new InvoiceLine
                            {
                                ProductId = session.ClassBlueprintId ?? string.Empty,
                                Description = ClassFormatLabel(session.Format),
                                Quantity = quantity,
                                UnitPrice = sessionFee,
                                LineDiscount = 0m,
                                AttendanceId = attendanceId,
                                CalendarSessionId = att.CalendarSessionId,
                                ProductTypeSnapshot = "CLASS",
                            }
                        }
                    };

                    // We cannot inject IInvoiceService into this fire-and-forget
                    // without a service locator pattern. Instead, use raw collection
                    // insert. The invoice status calculation (UNPAID) is done by
                    // CreateInvoiceAsync, but for this background path we do it manually.
                    invoice.Status = "UNPAID";
                    invoice.TotalGross = sessionFee * quantity;
                    invoice.TotalNet = sessionFee * quantity;
                    invoice.InvoiceNumber = $"SP-INV-{DateTime.UtcNow:yyMMdd}-{new Random().Next(1000, 9999)}";
                    await _invoices.InsertOneAsync(invoice);
                }
                catch
                {
                    // Must not fail the primary status update operation
                }
            });
        }

        return true;
    }

    public async Task<bool> UpdateAttendanceFlagsAsync(string attendanceId, bool isFreeClass, bool countsTowardsCommission)
    {
        var update = Builders<Attendance>.Update
            .Set(a => a.IsFreeClass, isFreeClass)
            .Set(a => a.CountsTowardsCommission, countsTowardsCommission);
        var result = await _attendances.UpdateOneAsync(a => a.Id == attendanceId, update);
        return result.ModifiedCount > 0;
    }

    // ── Studio Payment Collection ──────────────────────────────

    public async Task<object> CollectStudioPaymentAsync(
        string attendanceId, decimal amount, string paymentMethod,
        string? notes, IInvoiceService invoiceService, int? attendingSeats = null,
        IReadOnlyList<PaymentSplitLine>? paymentSplits = null,
        decimal? discountAmount = null)
    {
        // SPM-124 — PACKAGE_CREDIT settles the booking against the client's prepaid
        // wallet, so amount is irrelevant (no money changes hands). Only the cash /
        // monetary paths require a positive amount.
        var isCredit = string.Equals(paymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase);

        // SPM — Discount fix: `amount` is the NET amount actually collected;
        // `discount` is recorded separately so the invoice shows a real
        // discount line instead of silently folding it into the unit price
        // with no audit trail (the bug behind SP-INV-260826-0002).
        var discount = Math.Max(0m, discountAmount ?? 0m);

        if (!isCredit && amount <= 0)
            throw new InvalidOperationException("Amount must be greater than zero.");

        var attendance = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("Booking not found.");

        if (attendance.Status == "RESERVED" || attendance.PaymentMethod is "PAYOS_DEPOSIT" or "PAYOS_FULL" or "SEPAY_DEPOSIT" or "SEPAY_FULL" or "STRIPE_DEPOSIT" or "STRIPE_FULL")
            throw new BusinessRuleException("PAYMENT.USE_BALANCE_CHECKOUT",
                "Use the original invoice to settle online bookings.");
        // SPM-79 — A booking that was rescheduled away (or fully cancelled) is locked:
        // its seat/payment lives on the new booking (RESCHEDULED) or was voided with no
        // penalty (CANCELLED), so it can no longer take a payment.
        // NOTE: LATE_CANCEL is intentionally NOT locked — a late cancellation is a
        // penalty state, so the studio can still charge the late-cancel fee or deduct a
        // package credit per policy (a package client forfeits one credit).
        if (attendance.Status == "RESCHEDULED" || attendance.Status == "CANCELLED")
            throw new BusinessRuleException("BOOKING.NOT_COLLECTABLE",
                "This booking was rescheduled or cancelled and can no longer take a payment.");

        if (attendance.IsFreeClass)
            throw new InvalidOperationException("Cannot collect payment for a free class.");

        CalendarSession? session = null;
        if (!string.IsNullOrWhiteSpace(attendance.CalendarSessionId))
            session = await _sessions.Find(s => s.Id == attendance.CalendarSessionId).FirstOrDefaultAsync();

        // Partial attendance: when fewer people showed up than were booked (e.g. a
        // 3-seat booking where 2 arrived), the staff check in / charge only the
        // attendees. Shrink the booking to that count and release the no-show seat(s)
        // back to the class BEFORE settling, so both the credits deducted and the
        // money charged reflect who actually came.
        if (attendingSeats is int attend)
        {
            var booked = Math.Max(1, attendance.Quantity);
            if (attend < 1 || attend > booked)
                throw new BusinessRuleException("BOOKING.INVALID_ATTENDING",
                    $"Attending count must be between 1 and {booked}.");
            if (attend < booked)
            {
                // Re-base the outstanding balance to the attendee count so the
                // no-show seat(s) don't leave a phantom balance behind. The drop-in
                // path below then clears this with the payment; the credit path
                // zeroes it on settle.
                var newDue = PaymentService.DuoAwareTotal(session?.Format, session?.DropInPrice ?? 0m, attend, (await _settingsService.GetAsync()).PrivateDuoPrice);
                await _attendances.UpdateOneAsync(a => a.Id == attendance.Id,
                    Builders<Attendance>.Update
                        .Set(a => a.Quantity, attend)
                        .Set(a => a.AmountDueAtStudio, newDue));
                attendance.Quantity = attend;
                attendance.AmountDueAtStudio = newDue;
                if (!string.IsNullOrWhiteSpace(attendance.CalendarSessionId))
                    await ReleaseSessionCapacityAsync(attendance.CalendarSessionId, booked - attend);
            }
        }

        // SPM-124 — Settle via package credit. Mirrors WalkInCheckoutAsync's credit
        // mechanics: resolve a usable wallet for the session format (ACTIVE +
        // LOW_BALANCE), deduct one credit per booked seat, stamp the attendance as
        // fully paid by credit, and write a 0đ PAID invoice for the audit trail.
        // CAUTION: this debits REAL prepaid credits from the client's wallet.
        if (isCredit)
            return await SettleBookingWithCreditAsync(attendance, session, invoiceService);

        // Determine the expected amount from the session's snapshotted drop-in price,
        // multiplied by the number of seats this booking covers (a "book for 2"
        // party is one attendance with Quantity = 2). If the staff enters a
        // different amount, a note/reason is required.
        var seats = Math.Max(1, attendance.Quantity);
        var expectedAmount = PaymentService.DuoAwareTotal(session?.Format, session?.DropInPrice ?? 0m, seats, (await _settingsService.GetAsync()).PrivateDuoPrice);
        var previouslyPaid = attendance.AmountPaid ?? 0m;
        var remainingDueGross = expectedAmount > 0
            ? Math.Max(0, expectedAmount - previouslyPaid)
            : (attendance.AmountDueAtStudio ?? 0m);
        // Net of any Collect-time discount — this is what `amount` is validated
        // against. When discount = 0 this is byte-for-byte the original check.
        var remainingDue = Math.Max(0, remainingDueGross - discount);

        // A discount always requires a reason on file (audit trail for why the
        // studio gave money back), same bar as any other custom-amount deviation.
        if (discount > 0 && string.IsNullOrWhiteSpace(notes))
            throw new InvalidOperationException(
                "A note/reason is required when applying a discount at Collect time.");

        // If custom amount differs from remaining due and no reason given, reject.
        if (remainingDue > 0 && amount != remainingDue && string.IsNullOrWhiteSpace(notes))
            throw new InvalidOperationException(
                $"Amount ({amount:N0}) differs from expected ({remainingDue:N0}). A note/reason is required for custom amounts.");

        // ── Resolve the tender lines ──────────────────────────────────────────
        // A split payment (part cash + part card, …) is recorded as several
        // Payment ledger rows — one per {method, amount} — validated to sum to
        // the collected `amount`, so each income stream is credited its real
        // share and the analytics payment-method distribution stays accurate.
        // With no split supplied the whole amount is one row via `paymentMethod`,
        // byte-for-byte the original single-method behaviour (back-compat).
        List<PaymentSplitLine> tenders;
        if (paymentSplits != null && paymentSplits.Count > 0)
        {
            try
            {
                tenders = PaymentSplit.Validate(paymentSplits, amount);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException(ex.Message);
            }
        }
        else
        {
            tenders = new List<PaymentSplitLine>
            {
                new PaymentSplitLine
                {
                    Method = string.IsNullOrWhiteSpace(paymentMethod) ? "CASH" : paymentMethod,
                    Amount = amount,
                },
            };
        }

        // ── Check for existing linked invoice (e.g. from online partial payment) ──
        // If an invoice already exists for this attendance (created by STRIPE_DEPOSIT),
        // add the payment to it rather than creating a new one.
        var existingInvoice = await _invoices.Find(
            Builders<Invoice>.Filter.ElemMatch(
                i => i.Lines,
                Builders<InvoiceLine>.Filter.Eq(l => l.AttendanceId, attendanceId)
            )
        ).FirstOrDefaultAsync();

        string? invoiceId;
        string? invoiceNumber;

        if (existingInvoice != null && existingInvoice.Status != "PAID" && existingInvoice.Status != "VOIDED")
        {
            // Add payment to existing invoice (partial → paid) — one ledger row
            // per tender line so a split credits each income stream separately.
            // NOTE: `discount` is intentionally NOT applied here — this branch only
            // fires when an invoice already exists (e.g. a STRIPE_DEPOSIT partial
            // payment collecting the balance), and retroactively editing an
            // existing invoice's TotalDiscount/LineDiscount is out of scope for
            // this fix. A discount typed in on that path is silently ignored
            // rather than mis-applied; front-desk should discount at first
            // collection, not on a balance top-up.
            invoiceId = existingInvoice.Id;
            invoiceNumber = existingInvoice.InvoiceNumber;

            foreach (var t in tenders)
            {
                await invoiceService.AddPaymentAsync(existingInvoice.Id!, new Payment
                {
                    AmountPaid = t.Amount,
                    PaymentDate = DateTime.UtcNow,
                    PaymentMethod = t.Method,
                });
            }
        }
        else
        {
            // No existing invoice — create a new one (PAY_AT_STUDIO flow or admin-added booking)
            var invoiceNotes = string.IsNullOrWhiteSpace(notes)
                ? $"Studio collection for {session?.ClassName ?? "class"} on {(session == null ? "N/A" : StudioTime.Local(session.StartTime).ToString("yyyy-MM-dd"))}"
                : notes;

            // Gross = what was actually collected (net) plus the discount given —
            // so UnitPrice × Quantity − LineDiscount reconciles back to `amount`,
            // and the invoice shows a real, visible discount line instead of a
            // pre-shrunk unit price with no trace of the discount.
            var lineQuantity = Math.Max(1, attendance.Quantity);
            var grossAmount = amount + discount;

            var invoice = new Invoice
            {
                ClientId = attendance.ClientId,
                TotalDiscount = discount,
                TotalTax = 0m,
                IssueDate = DateTime.UtcNow,
                Notes = invoiceNotes,
                Lines = new List<InvoiceLine>
                {
                    new InvoiceLine
                    {
                        ProductId = session?.ClassBlueprintId ?? string.Empty,
                        Description = ClassFormatLabel(session?.Format),
                        Quantity = lineQuantity,
                        UnitPrice = grossAmount / lineQuantity,
                        LineDiscount = discount,
                        AttendanceId = attendanceId,
                        CalendarSessionId = attendance.CalendarSessionId,
                        ProductTypeSnapshot = "CLASS",
                    }
                }
            };

            var created = await invoiceService.CreateInvoiceAsync(invoice);
            invoiceId = created.Id;
            invoiceNumber = created.InvoiceNumber;

            // Add the full payment immediately — one ledger row per tender line so
            // a split payment credits each income stream its real share.
            foreach (var t in tenders)
            {
                await invoiceService.AddPaymentAsync(created.Id!, new Payment
                {
                    AmountPaid = t.Amount,
                    PaymentDate = DateTime.UtcNow,
                    PaymentMethod = t.Method,
                });
            }
        }

        // Update the Attendance's payment tracking fields atomically.
        // A discount is money forgiven, not still outstanding, so it must retire
        // the due balance exactly like the cash collected does — otherwise a
        // fully-discounted booking is left showing a phantom balance (and skips
        // the BOGO credit grant below, which gates on newAmountDue <= 0).
        // `remainingDue` (the fallback when AmountDueAtStudio was never
        // snapshotted) is already net-of-discount from the check above, so only
        // `amount` comes off it; `AmountDueAtStudio` holds the original GROSS
        // snapshot and needs both `amount` and `discount` subtracted.
        var newAmountPaid = previouslyPaid + amount;
        var newAmountDue = attendance.AmountDueAtStudio is decimal dueSnapshot
            ? Math.Max(0, dueSnapshot - amount - discount)
            : Math.Max(0, remainingDue - amount);

        var attUpdate = Builders<Attendance>.Update
            .Set(a => a.AmountPaid, newAmountPaid)
            .Set(a => a.AmountDueAtStudio, newAmountDue);

        // If no payment method was set (walk-in admin booking), stamp it now
        if (string.IsNullOrWhiteSpace(attendance.PaymentMethod))
            attUpdate = attUpdate.Set(a => a.PaymentMethod, "PAY_AT_STUDIO");

        await _attendances.UpdateOneAsync(a => a.Id == attendanceId, attUpdate);

        // BOGO ("Buy 1 Get 1 Free") reward — issue the free class credit only once
        // the first class is actually PAID (balance cleared here at the studio).
        if (newAmountDue <= 0m)
        {
            attendance.AmountDueAtStudio = newAmountDue; // keep local copy consistent
            await GrantBogoCreditIfEligibleAsync(attendance);
        }

        return new
        {
            invoiceId,
            invoiceNumber,
            amountCollected = amount,
            totalPaid = newAmountPaid,
            remainingDue = newAmountDue,
            paymentMethod,
        };
    }

    /// <summary>
    /// BOGO reward grant (studio-payment path). Mirrors the Stripe-path grant in
    /// PaymentService: one free GROUP credit (7-day expiry, value 0), idempotent via
    /// ClientPackage.SourceNote. Best-effort — never throws into the payment flow.
    /// </summary>
    private async Task GrantBogoCreditIfEligibleAsync(Attendance attendance)
    {
        try
        {
            if (!string.Equals(attendance.PromoCode, "BOGO", StringComparison.OrdinalIgnoreCase)) return;
            if (string.IsNullOrWhiteSpace(attendance.ClientId)) return;
            var note = "BOGO:" + attendance.Id;
            var already = await _clientPackages.Find(p => p.ClientId == attendance.ClientId && p.SourceNote == note).AnyAsync();
            if (already) return;

            await _clientPackages.InsertOneAsync(new ClientPackage
            {
                ClientId = attendance.ClientId,
                Format = "GROUP",
                TotalCredits = 1,
                CreditsUsed = 0,
                CreditsRemaining = 1,
                ActivationDate = DateTime.UtcNow,
                ExpiryDate = DateTime.UtcNow.AddDays(7),
                Status = "ACTIVE",
                FractionalValuePerClass = 0m,
                SourceNote = note,
            });
        }
        catch { /* reward must never break payment */ }
    }

    /// <summary>
    /// SPM-124 — Settle an existing PAY_AT_STUDIO booking using the client's prepaid
    /// package credit, deducting from the wallet exactly like WalkInCheckoutAsync's
    /// credit branch. Deducts one credit per booked seat (<see cref="Attendance.Quantity"/>,
    /// min 1) for the session's format, stamps the attendance fully paid by credit, and
    /// records a 0đ PAID invoice linked back to the attendance for the audit trail.
    /// CAUTION: this debits REAL prepaid credits — there is no money path here.
    /// </summary>
    private async Task<object> SettleBookingWithCreditAsync(
        Attendance attendance, CalendarSession? session, IInvoiceService invoiceService)
    {
        // Already settled by credit — don't double-deduct the wallet.
        if (string.Equals(attendance.PaymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase))
            throw new BusinessRuleException("BOOKING.ALREADY_CREDIT_PAID",
                "This booking has already been paid with package credit.");

        // Don't let a credit settlement erase a prior cash/card payment: the credit path
        // zeroes AmountPaid below, which would wipe a partial cash payment while its
        // invoice still stands (a debit/credit mismatch). Settle the remaining balance
        // with cash/card instead.
        if ((attendance.AmountPaid ?? 0m) > 0m)
            throw new BusinessRuleException("BOOKING.ALREADY_PARTIALLY_PAID",
                "This booking already has a payment recorded; settle the remaining balance with cash or card, not package credit.");

        // The session (and therefore its Format) is required to pick the right wallet.
        if (session == null || string.IsNullOrWhiteSpace(session.Format))
            throw new BusinessRuleException("BOOKING.NO_SESSION",
                "Cannot pay with package credit: this booking has no associated class session.");

        var format = session.Format;
        var seats = Math.Max(1, attendance.Quantity);

        // Duo Private packages — a PRIVATE booking settled for 2 seats prefers a
        // dedicated DUO-format package (1 credit) over 2 credits from a regular
        // PRIVATE package. Everything else resolves to itself unchanged. Both the
        // wallet lookup below and DeductCreditAsync must use this resolved pair.
        (format, seats) = await _walletService.ResolveBookingCreditBucketAsync(attendance.ClientId, format, seats);

        // Resolve a usable package (ACTIVE + LOW_BALANCE) for this client + format.
        var packages = (await _walletService.GetActivePackagesForClientAsync(attendance.ClientId, format)).ToList();
        if (packages.Count == 0)
            throw new BusinessRuleException("BOOKING.NO_PACKAGE",
                $"No active {format} package found for this client. Choose a cash/card payment instead.");

        var resolvedPackageId = packages.First().Id;

        // Deduct one credit per seat. DeductCreditAsync is atomic at the request level:
        // it returns false (no partial deduction) when total credits < seats.
        var deducted = await _walletService.DeductCreditAsync(
            attendance.ClientId, format, "pos-collect-" + attendance.Id, seats);
        if (!deducted)
            throw new BusinessRuleException("BOOKING.CREDIT_DEDUCTION_FAILED",
                "Insufficient credits for this booking. Please check the client's wallet or collect cash/card instead.");

        // Stamp the attendance as fully paid by credit (mirror walk-in credit booking).
        var attUpdate = Builders<Attendance>.Update
            .Set(a => a.PaymentMethod, "PACKAGE_CREDIT")
            .Set(a => a.PackageInstanceId, resolvedPackageId)
            .Set(a => a.AmountPaid, 0m)
            .Set(a => a.AmountDueAtStudio, 0m);
        await _attendances.UpdateOneAsync(a => a.Id == attendance.Id, attUpdate);

        // 0đ PAID invoice for the audit trail (no money changes hands — revenue was
        // captured when the package was purchased). Link the line to the attendance.
        var creditInvoice = new Invoice
        {
            ClientId = attendance.ClientId,
            TotalDiscount = 0m,
            TotalTax = 0m,
            IssueDate = DateTime.UtcNow,
            Notes = $"Studio collection (package credit): {session.ClassName} on {StudioTime.Local(session.StartTime):yyyy-MM-dd HH:mm}",
            PaymentMethod = "CREDIT",
            Lines = new List<InvoiceLine>
            {
                new InvoiceLine
                {
                    ProductId = session.ClassBlueprintId ?? string.Empty,
                    Description = ClassFormatLabel(session.Format),
                    Quantity = seats,
                    UnitPrice = 0m,
                    LineDiscount = 0m,
                    AttendanceId = attendance.Id,
                    CalendarSessionId = attendance.CalendarSessionId,
                    ProductTypeSnapshot = "CLASS",
                }
            }
        };

        var createdInvoice = await invoiceService.CreateInvoiceAsync(creditInvoice);

        // TotalNet = 0 → flip to PAID directly. No Payment row needed.
        await _invoices.UpdateOneAsync(
            i => i.Id == createdInvoice.Id,
            Builders<Invoice>.Update.Set(i => i.Status, "PAID"));

        return new
        {
            invoiceId = createdInvoice.Id,
            invoiceNumber = createdInvoice.InvoiceNumber,
            amountCollected = 0m,
            totalPaid = 0m,
            remainingDue = 0m,
            paymentMethod = "PACKAGE_CREDIT",
            usedCredit = true,
            packageInstanceId = resolvedPackageId,
            creditsDeducted = seats,
        };
    }

    // ━━ POS Walk-In Class Checkout ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

    public async Task<object> WalkInCheckoutAsync(
        string sessionId, string clientId, decimal amount,
        string paymentMethod, string? notes,
        IInvoiceService invoiceService,
        string? packageInstanceId = null,
        decimal? referralDiscountPct = null)
    {
        if (amount < 0) throw new InvalidOperationException("Amount cannot be negative.");

        // 1. Validate session exists and has capacity
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync()
            ?? throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Session not found.");

        if (session.Status != "SCHEDULED")
            throw new BusinessRuleException("BOOKING.SESSION_NOT_AVAILABLE", "This session is no longer available.");

        // Atomically claim the seat up-front so concurrent POS/online bookings of
        // the last spot can't overbook. Released again if a later step throws.
        if (!await TryClaimSessionCapacityAsync(sessionId, 1))
            throw new BusinessRuleException("BOOKING.SESSION_FULL", "This class is full. No spots available.");

        // 2. Duplicate-booking guard is intentionally skipped here.
        // The POS uses a lineKey (class::sessionId) to prevent accidentally
        // double-adding the same item. Reaching this endpoint means the
        // receptionist deliberately wants to add a second (or further) walk-in
        // seat for the same client on the same session — which is a valid
        // use-case (e.g., the client originally booked 1 seat online and now
        // walks in to buy another). The backend simply creates a second
        // Attendance row with BookingSource = "WALK_IN".

        // 3. Resolve client info for denormalized fields
        var client = await _clients.Find(c => c.Id == clientId).FirstOrDefaultAsync();
        var clientName = client?.FullName ?? "Walk-in";
        var clientPhone = client?.PhoneNumber;
        var clientEmail = client?.Email;

        // 4. Handle PACKAGE_CREDIT flow
        var isCredit = string.Equals(paymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase);
        string? resolvedPackageId = packageInstanceId;

        if (isCredit)
        {
            // Auto-match package if not specified
            if (string.IsNullOrWhiteSpace(resolvedPackageId))
            {
                var packages = await _walletService.GetActivePackagesForClientAsync(clientId, session.Format);
                var pkg = packages.FirstOrDefault();
                if (pkg == null)
                {
                    await ReleaseSessionCapacityAsync(sessionId, 1);
                    throw new BusinessRuleException("BOOKING.NO_PACKAGE",
                        $"No active {session.Format} package found for this client.");
                }
                resolvedPackageId = pkg.Id;
            }

            // Deduct credit BEFORE creating the attendance so we fail fast
            var deducted = await _walletService.DeductCreditAsync(clientId, session.Format, "pos-walkin-" + sessionId);
            if (!deducted)
            {
                await ReleaseSessionCapacityAsync(sessionId, 1);
                throw new BusinessRuleException("BOOKING.CREDIT_DEDUCTION_FAILED",
                    "Insufficient credits or package not available. Please check the client's wallet.");
            }
        }

        // 5. Determine drop-in price from session snapshot.
        //    If a partner referral discount was applied, the net price is the
        //    basis for amountDue so the studio never expects the discounted
        //    portion as outstanding balance.
        var basePrice = session.DropInPrice ?? 0m;
        var clampedDiscountPct = referralDiscountPct.HasValue
            ? Math.Clamp(referralDiscountPct.Value, 0m, 1m)
            : 0m;
        var discountAmount = Math.Round(basePrice * clampedDiscountPct, 0, MidpointRounding.AwayFromZero);
        var expectedPrice = basePrice - discountAmount;   // net class price after referral
        var actualPaid = isCredit ? 0m : amount;
        var amountDue = isCredit ? 0m : Math.Max(0, expectedPrice - amount);

        // 6. Create the Attendance (booking)
        var attendance = new Attendance
        {
            CalendarSessionId = sessionId,
            ClientId = clientId,
            Status = "BOOKED",
            BookedAt = DateTime.UtcNow,
            BookingReference = GenerateBookingReference(),
            ClientName = clientName,
            ClientPhone = clientPhone,
            ClientEmail = clientEmail,
            BookingSource = "WALK_IN",
            PaymentMethod = isCredit ? "PACKAGE_CREDIT" : "PAY_AT_STUDIO",
            PackageInstanceId = isCredit ? resolvedPackageId : null,
            AmountPaid = actualPaid,
            AmountDueAtStudio = amountDue,
            Quantity = 1,
            // Store the referral discount so the payroll service can apply
            // it when computing the instructor's commission.
            ReferralDiscountPct = clampedDiscountPct > 0m ? clampedDiscountPct : null,
        };
        // Seat already claimed atomically above; roll it back (and the credit) if
        // the attendance insert fails so capacity/credit never drift.
        try
        {
            await _attendances.InsertOneAsync(attendance);
        }
        catch
        {
            await ReleaseSessionCapacityAsync(sessionId, 1);
            if (isCredit && !string.IsNullOrWhiteSpace(resolvedPackageId))
                await _walletService.RefundCreditAsync(resolvedPackageId, "pos-walkin-" + sessionId);
            throw;
        }

        // P5-PWA — a POS walk-in sale is a real booking; notify like any booking.
        // A genuine walk-in booking ends the client's lapse — clear the win-back throttle.
        await ClearWinBackThrottleAsync(clientId);
        FireAndForgetManualBookingPush(attendance, session);
        // Manual booking confirmation email (board: "Manual booking confirmation email").
        FireAndForgetManualBookingEmail(attendance, session);

        // 8. Create linked Invoice + Payment via InvoiceService
        string? invoiceId = null;
        string? invoiceNumber = null;

        if (!isCredit)
        {
            var invoiceNotes = string.IsNullOrWhiteSpace(notes)
                ? $"POS walk-in: {session.ClassName} on {StudioTime.Local(session.StartTime):yyyy-MM-dd HH:mm}"
                : notes;

            var invoice = new Invoice
            {
                ClientId = clientId,
                TotalDiscount = 0m,
                TotalTax = 0m,
                IssueDate = DateTime.UtcNow,
                Notes = invoiceNotes,
                Lines = new List<InvoiceLine>
                {
                    new InvoiceLine
                    {
                        ProductId = session.ClassBlueprintId ?? string.Empty,
                        Description = ClassFormatLabel(session.Format),
                        Quantity = 1,
                        // Use the net (post-discount) price as UnitPrice so the
                        // invoice total reflects what the client actually owes.
                        UnitPrice = amount > 0 ? amount : expectedPrice,
                        // Record the referral discount amount for auditability.
                        LineDiscount = discountAmount,
                        AttendanceId = attendance.Id,
                        CalendarSessionId = sessionId,
                        ProductTypeSnapshot = "CLASS",
                    }
                }
            };

            var createdInvoice = await invoiceService.CreateInvoiceAsync(invoice);
            invoiceId = createdInvoice.Id;
            invoiceNumber = createdInvoice.InvoiceNumber;

            // Add payment (if amount > 0)
            if (amount > 0)
            {
                var payment = new Payment
                {
                    AmountPaid = amount,
                    PaymentDate = DateTime.UtcNow,
                    PaymentMethod = string.IsNullOrWhiteSpace(paymentMethod) ? "CASH" : paymentMethod,
                };
                await invoiceService.AddPaymentAsync(createdInvoice.Id!, payment);
            }
        }
        else
        {
            // PACKAGE_CREDIT — create a 0đ invoice for audit trail.
            // No money changes hands (revenue was captured when the package was purchased).
            // UnitPrice = 0 matches the POS cart display when "Use credit" is checked.
            var creditInvoiceNotes = $"POS walk-in (package credit): {session.ClassName} on {StudioTime.Local(session.StartTime):yyyy-MM-dd HH:mm}";
            var creditInvoice = new Invoice
            {
                ClientId = clientId,
                TotalDiscount = 0m,
                TotalTax = 0m,
                IssueDate = DateTime.UtcNow,
                Notes = creditInvoiceNotes,
                PaymentMethod = "CREDIT",
                Lines = new List<InvoiceLine>
                {
                    new InvoiceLine
                    {
                        ProductId = session.ClassBlueprintId ?? string.Empty,
                        Description = ClassFormatLabel(session.Format),
                        Quantity = 1,
                        UnitPrice = 0m,
                        LineDiscount = 0m,
                        AttendanceId = attendance.Id,
                        CalendarSessionId = sessionId,
                        ProductTypeSnapshot = "CLASS",
                    }
                }
            };

            var createdCreditInvoice = await invoiceService.CreateInvoiceAsync(creditInvoice);
            invoiceId = createdCreditInvoice.Id;
            invoiceNumber = createdCreditInvoice.InvoiceNumber;

            // TotalNet = 0 → flip UNPAID → PAID directly. No Payment row needed.
            await _invoices.UpdateOneAsync(
                i => i.Id == createdCreditInvoice.Id,
                Builders<Invoice>.Update.Set(i => i.Status, "PAID"));
        }

        return new
        {
            attendanceId = attendance.Id,
            bookingReference = attendance.BookingReference,
            invoiceId,
            invoiceNumber,
            className = session.ClassName,
            sessionStartTime = session.StartTime,
            amountPaid = actualPaid,
            amountDue,
            paymentMethod = isCredit ? "PACKAGE_CREDIT" : paymentMethod,
            usedCredit = isCredit,
        };
    }

    // ── Public Booking Methods ─────────────────────────────────

    public async Task<IEnumerable<CalendarSession>> GetPublicScheduleAsync(DateTime start, DateTime end, string? format, string? instructorId = null)
    {
        var filters = new List<FilterDefinition<CalendarSession>>
        {
            Builders<CalendarSession>.Filter.Gte(s => s.StartTime, start),
            Builders<CalendarSession>.Filter.Lte(s => s.StartTime, end),
            // Once a class has started it's no longer bookable — hide it from the
            // public schedule even if it falls inside the requested day/range.
            Builders<CalendarSession>.Filter.Gt(s => s.StartTime, DateTime.UtcNow),
            Builders<CalendarSession>.Filter.Eq(s => s.Status, "SCHEDULED"),
            Builders<CalendarSession>.Filter.Eq(s => s.BlockedReason, (string?)null),
            // SPM-91 — only public sessions appear on the public booking page.
            // Use Ne(false) (not Eq(true)) so existing documents that predate the
            // IsPublic field — where the field is ABSENT, not stored true — still
            // match and stay public. A strict Eq(true) would wrongly hide them.
            Builders<CalendarSession>.Filter.Ne(s => s.IsPublic, false),
            // Studio-rental (FREELANCE) sessions are internal business; they must
            // never appear on the client-facing booking portal.
            Builders<CalendarSession>.Filter.Ne(s => s.Origin, "FREELANCE")
        };

        if (!string.IsNullOrWhiteSpace(format))
        {
            // MAT is a sub-type of group class. When the public schedule requests
            // GROUP, include MAT sessions too so "The Mat" blueprints appear on the
            // Group Classes tab without needing a separate tab.
            var upper = format.ToUpperInvariant();
            if (upper == "GROUP")
            {
                filters.Add(Builders<CalendarSession>.Filter.In(s => s.Format, new[] { "GROUP", "MAT" }));
            }
            else
            {
                filters.Add(Builders<CalendarSession>.Filter.Eq(s => s.Format, upper));
            }
        }

        if (!string.IsNullOrWhiteSpace(instructorId))
        {
            filters.Add(Builders<CalendarSession>.Filter.Eq(s => s.InstructorId, instructorId));
        }

        var sessions = await _sessions.Find(Builders<CalendarSession>.Filter.And(filters))
            .SortBy(s => s.StartTime)
            .ToListAsync();

        // Hide fully-booked classes from the public booking page (group AND private).
        // A field-to-field (CurrentBookings < Capacity) compare doesn't translate to a
        // Mongo query cleanly, so it's applied in memory. Capacity <= 0 on legacy rows
        // is treated as "no cap set" → still shown.
        return sessions.Where(s => s.Capacity <= 0 || s.CurrentBookings < s.Capacity);
    }

    /// <summary>
    /// Atomically claims <paramref name="seats"/> seat(s) on a SCHEDULED session,
    /// guarding capacity inside a single <c>FindOneAndUpdate</c> so concurrent
    /// bookings of the last seat(s) can never overbook. Returns true when the
    /// seats were claimed; false when the session is missing / not SCHEDULED /
    /// would exceed capacity. On a successful claim, callers MUST release via
    /// <see cref="ReleaseSessionCapacityAsync"/> if a later step (e.g. the
    /// attendance insert) fails, so the counter never drifts.
    /// </summary>
    private async Task<bool> TryClaimSessionCapacityAsync(string sessionId, int seats)
    {
        if (seats <= 0) seats = 1;
        // $expr compares two fields in the same atomic op: CurrentBookings + seats <= Capacity.
        var capacityGuard = new BsonDocument("$expr", new BsonDocument("$lte", new BsonArray
        {
            new BsonDocument("$add", new BsonArray { "$CurrentBookings", seats }),
            "$Capacity"
        }));
        // Bookable statuses: upcoming (SCHEDULED) plus already-held classes
        // (COMPLETED / NO_SHOW) so admins can record historical / walk-in
        // attendance on past sessions (e.g. backfilling pre-launch bookings).
        // CANCELLED / BLOCKED sessions remain unbookable. Customer-facing paths
        // gate on SCHEDULED before ever reaching this claim, so they're unaffected.
        var filter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Eq(s => s.Id, sessionId),
            Builders<CalendarSession>.Filter.In(s => s.Status, new[] { "SCHEDULED", "COMPLETED", "NO_SHOW" }),
            new BsonDocumentFilterDefinition<CalendarSession>(capacityGuard));
        var updated = await _sessions.FindOneAndUpdateAsync(
            filter,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, seats),
            new FindOneAndUpdateOptions<CalendarSession> { ReturnDocument = ReturnDocument.After });
        return updated != null;
    }

    /// <summary>Compensating release for a previously-claimed seat count (used on rollback).</summary>
    private Task ReleaseSessionCapacityAsync(string sessionId, int seats) =>
        _sessions.UpdateOneAsync(s => s.Id == sessionId,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -Math.Max(1, seats)));

    public async Task<Attendance> ReserveSpotAsync(
        string sessionId,
        string clientId,
        string clientName,
        string clientPhone,
        string? clientEmail,
        string? packageInstanceId,
        string? goals = null,
        string? equipmentType = null,
        int quantity = 1,
        string? marketingSource = null,
        string? marketingDetail = null,
        string? promoCode = null,
        string? offerType = null)
    {
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null) throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Session not found.");
        if (session.Status != "SCHEDULED") throw new BusinessRuleException("BOOKING.SESSION_NOT_SCHEDULED", "This session is not available for booking.");
        // A class that has already started is no longer bookable (guards a stale
        // booking page that still shows a class which began after it was loaded).
        if (session.StartTime <= DateTime.UtcNow)
            throw new BusinessRuleException("BOOKING.SESSION_STARTED", "This class has already started and can no longer be booked.");
        // SPM-91 — private sessions are hidden from the public booking page and
        // must not be reservable through the public reserve path. Surface the
        // same "not found" code so the existence of a private session isn't
        // disclosed. Internal booking (AdminAddStudent / WalkIn) is unaffected.
        if (!session.IsPublic) throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Session not found.");

        if (quantity <= 0) quantity = 1;
        if (!string.IsNullOrWhiteSpace(offerType) || !string.IsNullOrWhiteSpace(promoCode))
        {
            var settings = await _settingsService.GetAsync();
            var configured = settings.Offers.FirstOrDefault(o => o.Enabled &&
                string.Equals(o.Type, offerType, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(o.PromoCode, promoCode, StringComparison.OrdinalIgnoreCase));
            if (configured == null || (configured.FirstTimeOnly && await _attendances.Find(a =>
                a.ClientId == clientId && a.Status != "CANCELLED" && a.Status != "RESERVED").AnyAsync()))
                throw new BusinessRuleException("PAYMENT.INVALID_OFFER", "This offer is unavailable.");
        }

        await using var reservationGate = await PaymentLock.TakeAsync(_paymentDb, $"reserve:{sessionId}:{clientId}");
        // ── P5-S01: Reservation deduplication ────────────────────────────
        // Check if this client already has an active RESERVED attendance for
        // this exact session. If so, refresh its timestamp and return it
        // instead of creating a new one. This prevents the
        // multiple-checkout-visits capacity leak.
        // (Looked up before the PRIVATE quantity clamp so a duo upgrade on a
        //  re-reservation isn't mistaken for someone else occupying the slot.)
        if (await _attendances.Find(a => a.CalendarSessionId == sessionId && a.ClientId == clientId &&
            a.Status == "BOOKED" && a.PaymentMethod != null && (a.PaymentMethod.StartsWith("PAYOS_") || a.PaymentMethod.StartsWith("SEPAY_")) &&
            a.BookedAt > DateTime.UtcNow.AddMinutes(-2)).AnyAsync())
            throw new BusinessRuleException("PAYMENT.CHECK_BOOKING", "Check your bookings before paying again.");
        var existingReserved = await _attendances.Find(a =>
            a.CalendarSessionId == sessionId &&
            a.ClientId == clientId &&
            a.Status == "RESERVED"
        ).FirstOrDefaultAsync();

        await using var bookingGate = existingReserved == null ? null :
            await PaymentLock.TakeAsync(_paymentDb, "booking:" + existingReserved.Id);
        if (existingReserved != null)
        {
            existingReserved = await _attendances.Find(a => a.Id == existingReserved.Id && a.Status == "RESERVED").FirstOrDefaultAsync()
                ?? throw new BusinessRuleException("PAYMENT.CHECK_BOOKING", "Check your bookings first.");
            if (existingReserved.CheckoutExpiresAt != null || existingReserved.PaymentMethod?.StartsWith("STRIPE") == true)
            {
                if (existingReserved.Quantity != quantity)
                    throw new BusinessRuleException("PAYMENT.PENDING", "Checkout is already in progress.");
                return existingReserved;
            }
        }
        // Quantity invariants:
        //   • SPM-98 "Make it a Duo Class" — a PRIVATE session may be booked as a
        //     duo (2 seats) by a single booker who covers both seats. We mirror the
        //     existing DUO format (capacity 2): the booker's single attendance carries
        //     Quantity=2, CurrentBookings is incremented by 2, and 2 credits / 2× the
        //     drop-in are charged via the same multi-seat path GROUP bookings use.
        //     A PRIVATE session is created with Capacity=1, so for the duo case we bump
        //     the session's effective capacity to 2 to make room for the second seat.
        //     Anything other than the 1-seat or duo (2-seat) case on a PRIVATE session
        //     is clamped to 1 so a malicious payload can't over-book a 1-to-1 class.
        if (session.Format == "PRIVATE")
        {
            // The booker may take the whole 1-on-1 slot as a duo only when nobody
            // ELSE holds a seat. Seats this client already reserved (the dedup row
            // we're about to refresh) don't count against them, so a 1→2 upgrade on
            // a re-reservation is still allowed.
            var othersBooked = session.CurrentBookings - (existingReserved?.Quantity ?? 0);
            if (quantity == 2 && othersBooked <= 0)
            {
                // Mirror DUO capacity-2: lift the 1-on-1 session's capacity to 2 so
                // the duo's second seat fits the shared capacity guard below. Only
                // raise it — never shrink an admin-configured larger capacity.
                if (session.Capacity < 2)
                {
                    await _sessions.UpdateOneAsync(
                        s => s.Id == sessionId,
                        Builders<CalendarSession>.Update.Set(s => s.Capacity, 2));
                    session.Capacity = 2;
                }
            }
            else
            {
                quantity = 1;
            }
        }

        if (existingReserved != null)
        {
            // Refresh the reservation timestamp so the cleanup job doesn't
            // expire it while the customer is still on the checkout page.
            var refreshUpdate = Builders<Attendance>.Update
                .Set(a => a.ReservedAt, DateTime.UtcNow)
                .Set(a => a.ClientName, clientName)
                .Set(a => a.ClientPhone, clientPhone)
                .Set(a => a.ClientEmail, clientEmail);

            // Update quantity if changed — adjust session capacity accordingly.
            if (existingReserved.Quantity != quantity)
            {
                var diff = quantity - existingReserved.Quantity;
                if (diff > 0)
                {
                    // Atomically claim the extra seat(s) — guards the same race as a fresh reserve.
                    if (!await TryClaimSessionCapacityAsync(sessionId, diff))
                    {
                        var spotsLeft = Math.Max(0, session.Capacity - session.CurrentBookings);
                        throw new BusinessRuleException(
                            "BOOKING.INSUFFICIENT_CAPACITY",
                            $"Only {spotsLeft} spot(s) remaining — cannot reserve {quantity}.");
                    }
                }
                else
                {
                    // Releasing seat(s) — no capacity guard needed.
                    await _sessions.UpdateOneAsync(s => s.Id == sessionId,
                        Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, diff));
                }
                refreshUpdate = refreshUpdate.Set(a => a.Quantity, quantity);
            }

            if (!string.IsNullOrWhiteSpace(packageInstanceId))
                refreshUpdate = refreshUpdate.Set(a => a.PackageInstanceId, packageInstanceId);
            if (!string.IsNullOrWhiteSpace(goals))
                refreshUpdate = refreshUpdate.Set(a => a.Goals, goals);
            if (!string.IsNullOrWhiteSpace(equipmentType))
                refreshUpdate = refreshUpdate.Set(a => a.EquipmentType, equipmentType);

            await _attendances.UpdateOneAsync(a => a.Id == existingReserved.Id, refreshUpdate);

            // Return the refreshed attendance — the caller gets the same
            // attendanceId it would have gotten from a fresh insert.
            existingReserved.ReservedAt = DateTime.UtcNow;
            existingReserved.ClientName = clientName;
            existingReserved.ClientPhone = clientPhone;
            existingReserved.ClientEmail = clientEmail;
            if (existingReserved.Quantity != quantity)
                existingReserved.Quantity = quantity;
            return existingReserved;
        }

        // ── No existing reservation — create fresh ───────────────────────
        // Atomically claim the seat(s) up-front so two customers racing for the
        // last spot can't both succeed (this used to be a check-then-Inc race).
        // A failed claim means full or no longer SCHEDULED.
        if (!await TryClaimSessionCapacityAsync(sessionId, quantity))
        {
            var spotsLeft2 = Math.Max(0, session.Capacity - session.CurrentBookings);
            // P4-S02 — Typed; the frontend branches on BOOKING.CAPACITY_REACHED to offer waitlist.
            if (spotsLeft2 <= 0)
                throw new BusinessRuleException("BOOKING.CAPACITY_REACHED", "Class is at full capacity.");
            // Issue #3 — multi-seat: surface remaining spots for a friendlier message.
            throw new BusinessRuleException(
                "BOOKING.INSUFFICIENT_CAPACITY",
                $"Only {spotsLeft2} spot(s) remaining — cannot reserve {quantity}.");
        }

        // Multiple bookings per session allowed (guests, rebooking, etc.).

        // ── Booking-page offer attach ────────────────────────────────────
        // The claimed offer (if any) is recorded on the booking so reception
        // sees it, reporting can count it, and the revenue pipeline can net the
        // discount. BRING_A_FRIEND books 2 seats but charges 1 — the free seat's
        // fee is stored as the promo discount so class revenue reflects one seat.
        var offer = (offerType ?? "").Trim().ToUpperInvariant();
        var isBringAFriend = offer == "BRING_A_FRIEND" && quantity >= 2;
        decimal? promoDiscount = null;
        if (isBringAFriend)
            promoDiscount = session.DropInPrice; // one seat free
        var normalisedPromo = string.IsNullOrWhiteSpace(promoCode) ? null : promoCode.Trim().ToUpperInvariant();

        var attendance = new Attendance
        {
            CalendarSessionId = sessionId,
            ClientId = clientId,
            PackageInstanceId = packageInstanceId,
            Status = "RESERVED", // NOT deducting credits — only reserved
            BookedAt = DateTime.UtcNow,
            ReservedAt = DateTime.UtcNow,
            GuestCheckoutToken = Guid.NewGuid().ToString("N"),
            BookingReference = GenerateBookingReference(),
            ClientName = clientName,
            ClientPhone = clientPhone,
            ClientEmail = clientEmail,
            BookingSource = "ONLINE",
            Goals = goals,
            EquipmentType = equipmentType ?? session.EquipmentType,
            Quantity = quantity,
            MarketingSource = string.IsNullOrWhiteSpace(marketingSource) ? null : marketingSource.Trim().ToLowerInvariant(),
            MarketingDetail = string.IsNullOrWhiteSpace(marketingDetail) ? null : marketingDetail.Trim(),
            PromoCode = normalisedPromo,
            IsBringAFriend = isBringAFriend,
            PromoDiscountAmount = promoDiscount,
        };
        // Seat(s) already claimed atomically above — just persist the attendance,
        // rolling the claim back if the insert fails so capacity never drifts.
        try
        {
            await _attendances.InsertOneAsync(attendance);
        }
        catch
        {
            await ReleaseSessionCapacityAsync(sessionId, quantity);
            throw;
        }

        // A genuine ONLINE reservation ends the client's lapse — clear the win-back
        // throttle (also cleared on Stripe confirmation in PaymentService).
        await ClearWinBackThrottleAsync(clientId);

        return attendance;
    }

    /// <inheritdoc />
    public async Task<List<(string Source, int Count)>> GetBookingSourceBreakdownAsync(DateTime from, DateTime to)
    {
        var rows = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.Eq(a => a.BookingSource, "ONLINE"),
                Builders<Attendance>.Filter.Gte(a => a.BookedAt, from),
                Builders<Attendance>.Filter.Lt(a => a.BookedAt, to),
                Builders<Attendance>.Filter.Nin(a => a.Status, new[] { "CANCELLED", "LATE_CANCEL", "RESERVED" })))
            .Project(a => a.MarketingSource)
            .ToListAsync();

        return rows
            .GroupBy(s => string.IsNullOrWhiteSpace(s) ? "direct" : s!.Trim().ToLowerInvariant())
            .Select(g => (Source: g.Key, Count: g.Count()))
            .OrderByDescending(x => x.Count)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<bool> ReleaseReservationAsync(string attendanceId, string? clientId = null)
    {
        await using var gate = await PaymentLock.TakeAsync(_paymentDb, "booking:" + attendanceId);
        // Build the filter — attendance must be RESERVED (not yet paid/confirmed).
        var filterBuilder = Builders<Attendance>.Filter;
        var filter = filterBuilder.Eq(a => a.Id, attendanceId) &
                     filterBuilder.Eq(a => a.Status, "RESERVED");

        // If clientId is provided, ownership-guard it so one customer can't
        // release another customer's reservation.
        if (!string.IsNullOrWhiteSpace(clientId))
            filter &= filterBuilder.Eq(a => a.ClientId, clientId);

        var attendance = await _attendances.Find(filter).FirstOrDefaultAsync();
        if (attendance == null) return false;

        if (attendance.CheckoutExpiresAt > DateTime.UtcNow) return false;
        var released = await _attendances.UpdateOneAsync(filter,
            Builders<Attendance>.Update.Set(a => a.Status, "CANCELLED"));
        if (released.ModifiedCount != 1) return false;

        // Free the capacity slot(s)
        if (!string.IsNullOrWhiteSpace(attendance.CalendarSessionId))
        {
            var qty = Math.Max(1, attendance.Quantity);
            await _sessions.UpdateOneAsync(
                s => s.Id == attendance.CalendarSessionId,
                Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -qty));

            // SPM-98 — restore the PRIVATE duo capacity bump. ReserveSpotAsync
            // raises a PRIVATE session's Capacity 1→2 to fit a duo's second seat.
            // If that duo is released/expired and no active (non-cancelled) seats
            // remain on the PRIVATE session, restore Capacity to 1 so the empty
            // 1-on-1 slot can't be double-booked by two unrelated single bookers.
            await RestorePrivateCapacityIfEmptyAsync(attendance.CalendarSessionId);
        }

        return true;
    }

    /// <summary>
    /// SPM-98 — when a PRIVATE session whose Capacity was bumped to 2 for a duo
    /// has no remaining active (non-cancelled) seats, restore Capacity to 1 so a
    /// freed 1-on-1 slot cannot be double-booked by two unrelated single bookers.
    /// </summary>
    private async Task RestorePrivateCapacityIfEmptyAsync(string sessionId)
    {
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null) return;
        if (session.Format != "PRIVATE" || session.Capacity <= 1) return;

        // Count seats still held by active (non-cancelled) attendances.
        var activeSeats = await _attendances
            .Find(a => a.CalendarSessionId == sessionId && a.Status != "CANCELLED")
            .ToListAsync();
        var heldSeats = activeSeats.Sum(a => Math.Max(1, a.Quantity));

        if (heldSeats <= 0)
        {
            await _sessions.UpdateOneAsync(
                s => s.Id == sessionId,
                Builders<CalendarSession>.Update.Set(s => s.Capacity, 1));
        }
    }

    /// <inheritdoc />
    public async Task<int> CleanupExpiredReservationsAsync(int expiryMinutes)
    {
        if (expiryMinutes <= 0) expiryMinutes = 15;
        var cutoff = DateTime.UtcNow.AddMinutes(-expiryMinutes);

        // Find all RESERVED attendances that are older than the cutoff.
        // Use ReservedAt when available, else fall back to BookedAt for
        // legacy rows that don't have the field yet.
        var expiredFilter = Builders<Attendance>.Filter.Eq(a => a.Status, "RESERVED") &
            (Builders<Attendance>.Filter.Lt(a => a.ReservedAt, cutoff) |
             (Builders<Attendance>.Filter.Eq(a => a.ReservedAt, (DateTime?)null) &
              Builders<Attendance>.Filter.Lt(a => a.BookedAt, cutoff)));

        var expired = await _attendances.Find(expiredFilter).ToListAsync();
        if (expired.Count == 0) return 0;

        var cleaned = 0;
        foreach (var att in expired)
        {
            // Release each one individually so the capacity bookkeeping is correct
            var released = await ReleaseReservationAsync(att.Id!);
            if (released) cleaned++;
        }

        return cleaned;
    }

    public async Task<Attendance?> GetByReferenceAsync(string bookingReference)
    {
        return await _attendances.Find(a => a.BookingReference == bookingReference).FirstOrDefaultAsync();
    }

    // ── Admin Enhancement Methods ──────────────────────────────

    public async Task<CalendarSession?> GetSessionByIdAsync(string sessionId)
    {
        return await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
    }

    // ── Customer Booking Portal — Class & Instructor Details ──

    public async Task<ClassBlueprint?> GetBlueprintByIdAsync(string? blueprintId)
    {
        if (string.IsNullOrWhiteSpace(blueprintId)) return null;
        return await _blueprints.Find(b => b.Id == blueprintId).FirstOrDefaultAsync();
    }

    public async Task<Staff?> GetInstructorByIdAsync(string? instructorId)
    {
        if (string.IsNullOrWhiteSpace(instructorId)) return null;
        return await _staff.Find(s => s.Id == instructorId).FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<Staff>> GetActiveInstructorsAsync()
    {
        return await _staff.Find(s => s.IsActive && (s.Role == "INSTRUCTOR" || s.Role == "HEADINSTRUCTOR"))
            .SortBy(s => s.Name)
            .ToListAsync();
    }

    public async Task<bool> CancelSessionAsync(string sessionId)
    {
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null) return false;

        // Set session to cancelled
        var sessionUpdate = Builders<CalendarSession>.Update.Set(s => s.Status, "CANCELLED");
        await _sessions.UpdateOneAsync(s => s.Id == sessionId, sessionUpdate);

        // Get all active bookings for this session
        var bookings = await _attendances.Find(a =>
            a.CalendarSessionId == sessionId &&
            a.Status != "CANCELLED"
        ).ToListAsync();

        // Cancel each booking and refund credits if applicable
        foreach (var booking in bookings)
        {
            var attendanceUpdate = Builders<Attendance>.Update.Set(a => a.Status, "CANCELLED");
            await _attendances.UpdateOneAsync(a => a.Id == booking.Id, attendanceUpdate);

            // Refund credit if a package was linked. Ledger-driven so multi-wallet
            // deductions are fully reversed; the PackageInstanceId fallback covers
            // legacy migrated rows that have no ledger trail.
            // SPM-108: only run the blind PackageInstanceId fallback when there is NO
            // ledger trail for this attendance. Otherwise a re-processed row (e.g. a
            // LATE_CANCEL/RESCHEDULED booking that already settled its ledger) would be
            // phantom-refunded a second credit (the observed 1 -> 2 bug).
            var (refunded, hasLedgerTrail) = await _walletService.RefundCreditByAttendanceWithTrailAsync(booking.Id!);
            if (!refunded && !hasLedgerTrail && !string.IsNullOrEmpty(booking.PackageInstanceId)
                && string.Equals(booking.PaymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase))
            {
                // Attach to the attendance the credit was DEDUCTED under (the original for
                // a carried reschedule), so the deduction nets to zero and can't be
                // re-refunded later (SPM-108). PaymentMethod check: a RESERVED-but-
                // never-confirmed booking has PackageInstanceId set as a UI hint only —
                // without this it would phantom-refund a credit that was never spent.
                await _walletService.RefundCreditAsync(
                    booking.PackageInstanceId, booking.RescheduledFromAttendanceId ?? booking.Id!);
            }
        }

        // P4-S02 — Mass-cancel any waitlist entries for the (now-cancelled) session.
        // There's nothing left to promote into, so the entries are inert noise on
        // the customer's my-bookings view. Cancel them silently.
        await _waitlistService.CancelAllForSessionAsync(sessionId);

        // SPM-101 — Notify each affected customer (email) + studio Admin/Manager
        // staff (push w/ email fallback) that this whole session was cancelled.
        // Fire-and-forget: a notification hiccup must never fail the cancel.
        NotifySessionCancelled(session, bookings);

        return true;
    }

    /// <summary>
    /// SPM-101 — fire-and-forget fan-out for an admin whole-session cancel:
    ///   (i) every affected customer via email (the customer-facing surface
    ///       has no push channel, so we email — same channel the booking
    ///       confirmation path uses), and
    ///   (ii) studio Admin/Manager staff via the notification publisher
    ///        (push with email fallback, gated by the per-role matrix).
    /// Each leg is wrapped so notification failures can't fail the cancel.
    /// </summary>
    private void NotifySessionCancelled(CalendarSession session, List<Attendance> bookings)
    {
        _ = Task.Run(async () =>
        {
            foreach (var booking in bookings)
            {
                if (string.IsNullOrWhiteSpace(booking.ClientEmail)) continue;
                try
                {
                    await _emailService.SendClassCancelledAsync(
                        booking.ClientEmail,
                        booking.ClientName ?? "Customer",
                        session.ClassName,
                        session.StartTime);
                }
                catch { /* email service already no-ops when SMTP is disabled */ }
            }

            try
            {
                var payload = new PushPayload
                {
                    Title = "Class cancelled",
                    Body  = $"{session.ClassName} · {StudioTime.Local(session.StartTime):ddd HH:mm} was cancelled · {bookings.Count} booking(s) affected",
                    Icon  = "/icons/icon-192.png",
                    Badge = "/icons/icon-192.png",
                    Url   = $"/admin/calendar?session={session.Id}",
                    Tag   = $"session-cancelled-{session.Id}",
                };
                await _notifications.PublishToRolesAsync(
                    new[] { "Admin", "Manager", "Owner" },
                    NotificationCategory.BookingCancelled,
                    payload);
            }
            catch { /* publisher already logs */ }
        });
    }

    private static readonly HashSet<string> ValidBlockScopes = new(StringComparer.OrdinalIgnoreCase)
        { "GLOBAL", "FORMAT", "DIFFICULTY" };

    // ── SPM-70: BLOCK-vs-class overlap enforcement ──────────────────────────
    //
    // OWNER DECISION (locked): a standalone BLOCK and a real class may NEVER
    // overlap in time — it's a HARD ERROR in BOTH directions. We deliberately
    // do NOT forbid normal concurrent classes here (the studio may run several
    // at once); the conflict is scoped strictly to BLOCK ↔ class collisions.
    //
    // A block's scope decides which classes it covers:
    //   GLOBAL      → every class
    //   FORMAT      → classes whose Format          == BlockScopeValue
    //   DIFFICULTY  → classes whose DifficultyLevel == BlockScopeValue
    //
    // Time overlap test (half-open intervals): StartTime < newEnd AND
    // EndTime > newStart. CANCELLED rows are ignored in both directions.

    /// <summary>
    /// Returns true when a real (non-BLOCK) class overlaps the given window and
    /// falls within the supplied block scope. Used when CREATING a block to
    /// reject a block that would collide with an existing class.
    /// </summary>
    private async Task<bool> HasOverlappingClassForBlockAsync(
        DateTime newStart, DateTime newEnd, string blockScope, string? blockScopeValue, string? excludeSessionId = null)
    {
        var fb = Builders<CalendarSession>.Filter;
        var filter = fb.And(
            fb.Ne(s => s.Origin, "BLOCK"),       // real classes only
            fb.Ne(s => s.Status, "CANCELLED"),   // ignore cancelled
            fb.Lt(s => s.StartTime, newEnd),
            fb.Gt(s => s.EndTime, newStart));

        // Honour the same scope semantics the block scopes use.
        if (string.Equals(blockScope, "FORMAT", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(blockScopeValue))
            filter &= fb.Eq(s => s.Format, blockScopeValue);
        else if (string.Equals(blockScope, "DIFFICULTY", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(blockScopeValue))
            filter &= fb.Eq(s => s.DifficultyLevel, blockScopeValue);

        if (!string.IsNullOrWhiteSpace(excludeSessionId))
            filter &= fb.Ne(s => s.Id, excludeSessionId);

        return await _sessions.Find(filter).AnyAsync();
    }

    /// <summary>
    /// Returns true when an existing BLOCK overlaps the given window AND its
    /// scope covers a class with the supplied Format / DifficultyLevel. Used
    /// when CREATING a class to reject a class that would collide with a block.
    /// </summary>
    private async Task<bool> HasOverlappingBlockForClassAsync(
        DateTime newStart, DateTime newEnd, string? classFormat, string? classDifficulty, string? excludeSessionId = null)
    {
        var fb = Builders<CalendarSession>.Filter;
        var filter = fb.And(
            fb.Eq(s => s.Origin, "BLOCK"),       // blocks only
            fb.Ne(s => s.Status, "CANCELLED"),   // ignore cancelled
            fb.Lt(s => s.StartTime, newEnd),
            fb.Gt(s => s.EndTime, newStart),
            // A block covers this class when it is GLOBAL, or FORMAT/DIFFICULTY
            // scoped to the matching value. Comparing against the class's own
            // Format / DifficultyLevel keeps the scope semantics symmetric with
            // HasOverlappingClassForBlockAsync.
            fb.Or(
                fb.Eq(s => s.BlockScope, "GLOBAL"),
                fb.And(fb.Eq(s => s.BlockScope, "FORMAT"),     fb.Eq(s => s.BlockScopeValue, classFormat)),
                fb.And(fb.Eq(s => s.BlockScope, "DIFFICULTY"), fb.Eq(s => s.BlockScopeValue, classDifficulty))));

        if (!string.IsNullOrWhiteSpace(excludeSessionId))
            filter &= fb.Ne(s => s.Id, excludeSessionId);

        return await _sessions.Find(filter).AnyAsync();
    }

    /// <summary>
    /// SPM-70 — guard a real-class creation against any overlapping BLOCK.
    /// Throws <c>BUSINESS.BLOCK_OVERLAPS_CLASS</c> when the class would land on
    /// top of a block that covers it. No-op for sessions with no time window.
    /// </summary>
    private async Task EnsureNoBlockConflictForClassAsync(CalendarSession session)
    {
        if (session.EndTime <= session.StartTime) return; // nothing to test
        if (await HasOverlappingBlockForClassAsync(session.StartTime, session.EndTime, session.Format, session.DifficultyLevel, session.Id))
            throw new BusinessRuleException(
                "BUSINESS.BLOCK_OVERLAPS_CLASS",
                "This time overlaps a blocked period. Remove the block first, or choose a different time.");
    }

    public async Task<bool> BlockTimeSlotAsync(CalendarSession blockedSlot)
    {
        blockedSlot.Status = "BLOCKED";
        blockedSlot.Origin = "BLOCK"; // D6: blocks stored with Origin = BLOCK for calendar styling
        blockedSlot.BlockScope ??= "GLOBAL"; // Default to global block if scope not specified
        blockedSlot.BlockScope = blockedSlot.BlockScope.ToUpperInvariant();

        // Defensive: block sessions have no blueprint or instructor.
        // Coerce empty strings to null so the [BsonRepresentation(ObjectId)] attributes
        // don't throw a BsonSerializationException on InsertOne.
        if (string.IsNullOrWhiteSpace(blockedSlot.ClassBlueprintId)) blockedSlot.ClassBlueprintId = null;
        if (string.IsNullOrWhiteSpace(blockedSlot.InstructorId))     blockedSlot.InstructorId     = null;

        // Validate block scope
        if (!ValidBlockScopes.Contains(blockedSlot.BlockScope))
            throw new BusinessRuleException("BLOCK.INVALID_SCOPE",
                $"Invalid block scope '{blockedSlot.BlockScope}'. Must be GLOBAL, FORMAT, or DIFFICULTY.");

        if (blockedSlot.BlockScope != "GLOBAL" && string.IsNullOrWhiteSpace(blockedSlot.BlockScopeValue))
            throw new BusinessRuleException("BLOCK.MISSING_SCOPE_VALUE",
                $"Block scope '{blockedSlot.BlockScope}' requires a scope value (e.g., GROUP, BEGINNER).");

        // GLOBAL blocks don't need a scope value
        if (blockedSlot.BlockScope == "GLOBAL")
            blockedSlot.BlockScopeValue = null;

        // SPM-70 — HARD ERROR: a standalone block must not overlap a real class
        // that its scope covers. Reject creation (the other direction is enforced
        // in the session-creation methods).
        if (await HasOverlappingClassForBlockAsync(
                blockedSlot.StartTime, blockedSlot.EndTime, blockedSlot.BlockScope, blockedSlot.BlockScopeValue))
            throw new BusinessRuleException(
                "BUSINESS.BLOCK_OVERLAPS_CLASS",
                "This block overlaps an existing class. Cancel or move the class first, or choose a different time.");

        blockedSlot.CurrentBookings = 0;
        blockedSlot.Capacity = 0;
        await _sessions.InsertOneAsync(blockedSlot);
        return true;
    }

    /// <summary>
    /// Hard-delete a blocked time slot. Only deletes documents whose
    /// Status == BLOCKED to prevent accidental deletion of real sessions.
    /// SPM-70 — also require Origin == BLOCK so a real class that was merely
    /// "blocked" (Status == BLOCKED but Origin != BLOCK) is never deleted here;
    /// those are reverted via <see cref="SetSessionBlockedAsync"/> instead.
    /// </summary>
    public async Task<bool> UnblockTimeSlotAsync(string sessionId)
    {
        var result = await _sessions.DeleteOneAsync(
            s => s.Id == sessionId && s.Status == "BLOCKED" && s.Origin == "BLOCK");
        return result.DeletedCount > 0;
    }

    /// <summary>
    /// SPM-70 — "Block this class": flip a REAL session's Status to BLOCKED (so it
    /// leaves the public booking page and refuses reservations) and back again,
    /// WITHOUT deleting the document. Standalone blocks (Origin == BLOCK) are not
    /// handled here — use Block/UnblockTimeSlot for those.
    ///
    /// <para>OWNER DECISION (SPM-117, supersedes SPM-70): blocking is permitted
    /// even when the session has bookings. Existing bookings are LEFT AS-IS — we
    /// do NOT cancel, refund, or reschedule them; the class simply leaves the
    /// public booking page. The admin UI confirms before blocking a class that
    /// still has attendees.</para>
    ///
    /// <para>Reverting restores the session to SCHEDULED (the only publicly
    /// bookable status, and the status a 0-booking real session carries before
    /// being blocked).</para>
    /// </summary>
    public async Task<bool> SetSessionBlockedAsync(string sessionId, bool blocked)
    {
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null)
            throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Session not found.");

        // Guard against operating on a standalone BLOCK marker — those are not
        // real classes and are managed via Block/UnblockTimeSlot.
        if (session.Origin == "BLOCK")
            throw new BusinessRuleException(
                "BUSINESS.NOT_A_REAL_CLASS",
                "This is a standalone block, not a class. Use remove-block instead.");

        if (blocked)
        {
            // No-op if already blocked.
            if (session.Status == "BLOCKED") return false;

            // SPM-117 — blocking a class that still has booked attendees is now
            // allowed. Existing bookings are intentionally left untouched (no
            // cancel / refund / reschedule); the class merely leaves the public
            // booking page. The admin UI confirms before this point.
            var blockDef = Builders<CalendarSession>.Update
                .Set(s => s.Status, "BLOCKED")
                .Set(s => s.UpdatedAt, DateTime.UtcNow);
            var blockResult = await _sessions.UpdateOneAsync(s => s.Id == sessionId, blockDef);
            return blockResult.ModifiedCount > 0;
        }

        // Revert: only act on a real session currently in the BLOCKED state.
        if (session.Status != "BLOCKED") return false;

        var revertDef = Builders<CalendarSession>.Update
            .Set(s => s.Status, "SCHEDULED")
            .Set(s => s.UpdatedAt, DateTime.UtcNow);
        var revertResult = await _sessions.UpdateOneAsync(s => s.Id == sessionId, revertDef);
        return revertResult.ModifiedCount > 0;
    }

    public async Task<bool> SetSessionCommissionOverrideAsync(string sessionId, decimal? amount)
    {
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null)
            throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Session not found.");

        // A standalone BLOCK marker is not a real class and pays no commission.
        if (session.Origin == "BLOCK")
            throw new BusinessRuleException(
                "BUSINESS.NOT_A_REAL_CLASS",
                "This is a standalone block, not a class. It cannot carry a commission override.");

        // Non-negative only; clearing (null) reverts to the computed rate/tier.
        if (amount is < 0m)
            throw new BusinessRuleException(
                "BUSINESS.NEGATIVE_COMMISSION",
                "Commission override cannot be negative.");

        var def = Builders<CalendarSession>.Update
            .Set(s => s.CommissionOverride, amount)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);
        var result = await _sessions.UpdateOneAsync(s => s.Id == sessionId, def);
        // The session was found above, so a no-op write (same value / clearing an
        // already-clear override) is still a success — key off MatchedCount.
        return result.MatchedCount > 0;
    }

    public async Task<bool> UpdateSessionAsync(string sessionId, CalendarSession updated)
    {
        // SPM-87 — load the existing session FIRST so we can detect an
        // instructor re-assignment (old vs new InstructorId) after the save.
        var existing = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();

        // SPM-122 — InstructorId is [BsonRepresentation(ObjectId)]; an empty string can't
        // serialize as an ObjectId. Normalize blank -> null before the Set().
        updated.InstructorId = string.IsNullOrWhiteSpace(updated.InstructorId) ? null : updated.InstructorId;

        var updateDef = Builders<CalendarSession>.Update
            .Set(s => s.InstructorId, updated.InstructorId)
            .Set(s => s.InstructorName, updated.InstructorName)
            .Set(s => s.ClassName, updated.ClassName)
            .Set(s => s.FocusArea, updated.FocusArea)
            .Set(s => s.DifficultyLevel, updated.DifficultyLevel)
            .Set(s => s.Capacity, updated.Capacity)
            .Set(s => s.StartTime, updated.StartTime)
            .Set(s => s.EndTime, updated.EndTime);

        var result = await _sessions.UpdateOneAsync(s => s.Id == sessionId, updateDef);

        // SPM-87 — notify the newly-assigned instructor (push + email-fallback)
        // only when the instructor actually changed, so no-op saves stay quiet.
        NotifyInstructorReassignedIfChanged(existing, updated);

        return result.ModifiedCount > 0;
    }

    public async Task<Attendance> AdminAddStudentAsync(string sessionId, string clientId, string clientName, string? clientPhone, int quantity = 1)
    {
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null) throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Session not found.");

        // SPM-126 — The duplicate-booking guard is intentionally omitted here.
        // The owner wants admins to add the same client to a session more than once
        // (e.g. the client is bringing a guest, or buying a second seat at the desk).
        // Each add is a distinct Attendance row and bumps CurrentBookings by the seat
        // quantity. This mirrors WalkInCheckoutAsync, which by design also skips the
        // guard. The customer-facing BookClientAsync guard is unaffected.

        // Capacity guard — enforce even for admin adds. Accounts for the requested
        // quantity so a 2-seat add against 1 remaining spot is rejected.
        var requestedSeats = Math.Max(1, quantity);
        if (string.Equals(session.Format, "PRIVATE", StringComparison.OrdinalIgnoreCase))
        {
            // SPM-98 — Duo private. A PRIVATE session is created with Capacity=1 (a
            // 1-on-1 slot). The studio may instead run it as a DUO — two clients in
            // the same private session. Mirror ReserveSpotAsync's duo rule for the
            // admin/desk add path: clamp any private add to at most 2 seats, ensure
            // the class stays within the duo cap of 2 total, then lift the session's
            // Capacity 1→2 so the second seat (one booker taking ×2, OR a distinct
            // second client taking ×1) fits the atomic capacity guard below. Only ever
            // raise it — never shrink an admin-configured larger capacity.
            requestedSeats = Math.Min(requestedSeats, 2);
            var wouldHold = session.CurrentBookings + requestedSeats;
            if (wouldHold > 2)
                throw new BusinessRuleException("BOOKING.PRIVATE_DUO_MAX",
                    "A private session can hold at most 2 people (duo). Remove a seat before adding another.");
            if (session.Capacity < wouldHold)
            {
                await _sessions.UpdateOneAsync(
                    s => s.Id == sessionId,
                    Builders<CalendarSession>.Update.Set(s => s.Capacity, 2));
                session.Capacity = 2;
            }
        }
        var spotsLeft = session.Capacity - session.CurrentBookings;
        if (spotsLeft <= 0)
            throw new BusinessRuleException("BOOKING.CAPACITY_REACHED", "This class is at full capacity.");
        if (requestedSeats > spotsLeft)
            throw new BusinessRuleException("BOOKING.CAPACITY_REACHED",
                $"Only {spotsLeft} spot{(spotsLeft == 1 ? "" : "s")} remaining. Cannot add {requestedSeats} seat{(requestedSeats == 1 ? "" : "s")}.");

        // SPM-120 — A manual admin/instructor add is an UNPAID booking that the studio
        // must collect for at the desk. Mirror the WalkInCheckout snapshot logic so the
        // POS "collect" card surfaces the correct outstanding balance instead of ₫0:
        // stamp PaymentMethod = PAY_AT_STUDIO and snapshot the amount due, duo-aware —
        // a PRIVATE session added up to 2 seats bills the flat duo rate, not 2x the
        // drop-in (DuoAwareTotal; matches how the SPM-98 checkbox prices it at booking
        // time). For a free class (DropInPrice 0 or null) the due stays 0.
        // No invoice is created here — CollectStudioPaymentAsync creates and links one
        // at collect time via InvoiceLine.AttendanceId.
        var addSettings = await _settingsService.GetAsync();
        var amountDue = PaymentService.DuoAwareTotal(session.Format, session.DropInPrice ?? 0m, requestedSeats, addSettings.PrivateDuoPrice);

        var attendance = new Attendance
        {
            CalendarSessionId = sessionId,
            ClientId = clientId,
            Status = "BOOKED",
            BookedAt = DateTime.UtcNow,
            BookingReference = GenerateBookingReference(),
            ClientName = clientName,
            ClientPhone = clientPhone,
            BookingSource = "WALK_IN",
            PaymentMethod = "PAY_AT_STUDIO",
            AmountPaid = null,
            AmountDueAtStudio = amountDue,
            Quantity = requestedSeats,
        };
        // Atomically claim the seat(s) before persisting so concurrent adds/bookings can't overbook.
        if (!await TryClaimSessionCapacityAsync(sessionId, requestedSeats))
            throw new BusinessRuleException("BOOKING.CAPACITY_REACHED", "This class is at full capacity.");
        try
        {
            await _attendances.InsertOneAsync(attendance);
        }
        catch
        {
            await ReleaseSessionCapacityAsync(sessionId, requestedSeats);
            throw;
        }

        // P5-PWA — a manual desk booking (admin / receptionist / instructor add)
        // is a real booking too, so fire the same "New booking" push the customer
        // self-service path fires. Fire-and-forget: never fails the booking.
        // A genuine desk booking ends the client's lapse — clear the win-back throttle.
        await ClearWinBackThrottleAsync(clientId);
        FireAndForgetManualBookingPush(attendance, session);
        // Manual booking confirmation email (board: "Manual booking confirmation email").
        FireAndForgetManualBookingEmail(attendance, session);

        return attendance;
    }

    /// <summary>
    /// Board card "Manual booking confirmation email" — send the customer the same
    /// booking-confirmation email the online flow sends, but for MANUAL desk bookings
    /// (staff/receptionist: credit book via BookClientAsync, POS walk-in via
    /// WalkInCheckoutAsync, and admin/instructor add-to-session via AdminAddStudentAsync).
    /// These paths create a BOOKED Attendance directly and never pass through
    /// PaymentService, so they were the only booking-create routes that never emailed
    /// the client.
    ///
    /// No double-send: ONLINE bookings are created RESERVED by ReserveSpotAsync and are
    /// emailed by PaymentService.FireAndForgetBookingEmail at the RESERVED→BOOKED
    /// transition — they never reach these manual methods. Mirrors the exact
    /// SendBookingConfirmationAsync arguments used by CustomerAuthService.
    ///
    /// The manual create paths don't all denormalise the client's email/name onto the
    /// Attendance (BookClientAsync/AdminAddStudentAsync only carry the ClientId), so the
    /// email/name is resolved from the Client record when missing. Guarded on a non-empty
    /// email; fire-and-forget so a mail failure never fails the booking.
    /// </summary>
    private void FireAndForgetManualBookingEmail(Attendance attendance, CalendarSession session)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var email = attendance.ClientEmail;
                var name = attendance.ClientName;
                if (string.IsNullOrWhiteSpace(email) && !string.IsNullOrWhiteSpace(attendance.ClientId))
                {
                    var client = await _clients.Find(c => c.Id == attendance.ClientId).FirstOrDefaultAsync();
                    if (client is not null)
                    {
                        if (string.IsNullOrWhiteSpace(email)) email = client.Email;
                        if (string.IsNullOrWhiteSpace(name)) name = client.FullName;
                    }
                }

                if (string.IsNullOrWhiteSpace(email)) return; // no address on file — nothing to send

                await _emailService.SendBookingConfirmationAsync(
                    email,
                    string.IsNullOrWhiteSpace(name) ? "Customer" : name,
                    attendance.BookingReference,
                    session.ClassName,
                    session.InstructorName,
                    session.StartTime,
                    session.Format,
                    session.EndTime);
            }
            catch { /* email service already logs; never fail the booking over a mail error */ }
        });
    }

    /// <summary>
    /// SPM — win-back throttle reset. A genuine new booking ends a client's
    /// "lapse", so clear <see cref="Client.WinBackEmailSentAt"/> to re-arm a
    /// future win-back email if they lapse again (RetentionReminderService).
    /// Best-effort: a failure here must never fail the booking that triggered it.
    /// </summary>
    private async Task ClearWinBackThrottleAsync(string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return;
        try
        {
            await _clients.UpdateOneAsync(
                c => c.Id == clientId,
                Builders<Client>.Update.Set(c => c.WinBackEmailSentAt, (DateTime?)null));
        }
        catch { /* throttle reset is best-effort; never break a booking */ }
    }

    /// <summary>
    /// Mirror of PaymentService.FireAndForgetBookingPush for the manual admin/
    /// receptionist/instructor add path, which doesn't go through PaymentService.
    /// Notifies the session's instructor plus studio Admin/Manager/Owner roles.
    /// </summary>
    private void FireAndForgetManualBookingPush(Attendance attendance, CalendarSession session)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var who = string.IsNullOrWhiteSpace(attendance.ClientName) ? "A client" : attendance.ClientName;
                var payload = new PushPayload
                {
                    Title = "✨ New booking",
                    Body  = $"{who} — {session.ClassName} · {StudioTime.Local(session.StartTime):ddd HH:mm}",
                    Icon  = "/icons/icon-192.png",
                    Badge = "/icons/icon-192.png",
                    Url   = $"/admin/calendar?session={session.Id}",
                    Tag   = $"booking-{attendance.Id}",
                };

                // The session's instructor (if their Staff row links to a login user).
                if (!string.IsNullOrWhiteSpace(session.InstructorId))
                {
                    var instructor = await _staff.Find(s => s.Id == session.InstructorId).FirstOrDefaultAsync();
                    if (instructor is not null && !string.IsNullOrWhiteSpace(instructor.UserId))
                        await _notifications.PublishAsync(instructor.UserId, NotificationCategory.NewBooking, payload);
                }

                // Studio admins + managers always get notified.
                await _notifications.PublishToRolesAsync(
                    new[] { "Admin", "Manager", "Owner" }, NotificationCategory.NewBooking, payload);
            }
            catch { /* publisher already logs */ }
        });
    }

    /// <inheritdoc />
    public async Task<List<Attendance>> SplitBookingAsync(string attendanceId, List<SplitSeatDto> extraPeople)
    {
        var original = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync();
        if (original == null) throw new NotFoundException("BOOKING.NOT_FOUND", "Booking not found.");

        var seats = Math.Max(1, original.Quantity);
        if (seats < 2)
            throw new BusinessRuleException("BOOKING.NOT_SPLITTABLE",
                "This booking is for a single seat and cannot be split.");

        // Splitting redistributes seats within an UNPAID pay-at-studio booking. A
        // booking that is already paid, or settled with a package credit, has
        // invoices/credit ledger entries tied to it that a naive split would break.
        if ((original.AmountPaid ?? 0m) > 0m)
            throw new BusinessRuleException("BOOKING.ALREADY_PAID",
                "This booking has already been paid and can't be split. Refund/void it first.");
        if (string.Equals(original.PaymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase))
            throw new BusinessRuleException("BOOKING.CREDIT_BOOKING",
                "A credit-settled booking can't be split.");
        if (original.Status is "CANCELLED" or "LATE_CANCEL" or "RESCHEDULED")
            throw new BusinessRuleException("BOOKING.INACTIVE", "This booking is no longer active.");

        var extra = (extraPeople ?? new List<SplitSeatDto>())
            .Where(p => !string.IsNullOrWhiteSpace(p.ClientId)).ToList();
        // Peel off 1..(seats-1) people; the original booking keeps the remainder.
        // This supports both a one-at-a-time UI and a split-all-at-once call.
        if (extra.Count < 1 || extra.Count > seats - 1)
            throw new BusinessRuleException("BOOKING.SPLIT_COUNT",
                $"This booking covers {seats} seats. You can split off between 1 and {seats - 1} " +
                $"{(seats - 1 == 1 ? "person" : "people")}.");

        var session = await _sessions.Find(s => s.Id == original.CalendarSessionId).FirstOrDefaultAsync();
        var perSeat = session?.DropInPrice ?? 0m;

        // Reduce the original row by the number of seats peeled off.
        var remainingSeats = seats - extra.Count;
        await _attendances.UpdateOneAsync(
            a => a.Id == attendanceId,
            Builders<Attendance>.Update
                .Set(a => a.Quantity, remainingSeats)
                .Set(a => a.AmountDueAtStudio, perSeat * remainingSeats));

        // One single-seat row per additional person. Capacity is intentionally NOT
        // re-claimed: the seats were already counted when the original multi-seat
        // booking claimed them, so the class occupancy is unchanged by the split.
        var created = new List<Attendance>();
        foreach (var p in extra)
        {
            var row = new Attendance
            {
                CalendarSessionId = original.CalendarSessionId,
                ClientId = p.ClientId,
                Status = original.Status,
                BookedAt = DateTime.UtcNow,
                BookingReference = GenerateBookingReference(),
                ClientName = string.IsNullOrWhiteSpace(p.ClientName) ? "Walk-in" : p.ClientName,
                ClientPhone = p.ClientPhone,
                BookingSource = original.BookingSource,
                PaymentMethod = "PAY_AT_STUDIO",
                AmountPaid = null,
                AmountDueAtStudio = perSeat,
                Quantity = 1,
            };
            await _attendances.InsertOneAsync(row);
            created.Add(row);
        }

        return created;
    }

    /// <inheritdoc />
    public async Task<Attendance> AdjustAttendeeQuantityAsync(string sessionId, string attendanceId, int newQuantity)
    {
        var att = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync();
        if (att == null || att.CalendarSessionId != sessionId)
            throw new NotFoundException("BOOKING.NOT_FOUND", "Booking not found on this session.");
        if (att.Status is "CANCELLED" or "LATE_CANCEL" or "RESCHEDULED")
            throw new BusinessRuleException("BOOKING.INACTIVE", "This booking is no longer active.");
        // A bring-a-friend booking is Quantity=2 with one seat free — resizing it would
        // break the promo accounting. Refuse (same spirit as the SplitBooking guards).
        if (att.IsBringAFriend)
            throw new BusinessRuleException("BOOKING.BRING_A_FRIEND",
                "A bring-a-friend booking has a free seat and can't be resized. Remove and re-add to change it.");

        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null) throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Session not found.");

        if (newQuantity < 1)
            throw new BusinessRuleException("BOOKING.MIN_ONE_SEAT",
                "A booking must keep at least one seat. Use Remove to cancel it entirely.");

        var isPrivate = string.Equals(session.Format, "PRIVATE", StringComparison.OrdinalIgnoreCase);
        if (isPrivate && newQuantity > 2)
            throw new BusinessRuleException("BOOKING.PRIVATE_DUO_MAX",
                "A private session can hold at most 2 people (duo).");

        var current = Math.Max(1, att.Quantity);
        var delta = newQuantity - current;
        if (delta == 0) return att;

        var isCredit = string.Equals(att.PaymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase);
        // A cash/card-paid booking carries an invoice/payment that an in-place resize
        // would desync — refuse it (mirrors SplitBookingAsync's ALREADY_PAID guard).
        // Package-credit and unpaid pay-at-studio bookings are handled below.
        if (!isCredit && (att.AmountPaid ?? 0m) > 0m)
            throw new BusinessRuleException("BOOKING.ALREADY_PAID",
                "This booking has already been paid and can't be resized here. Remove and re-add instead.");

        if (delta > 0)
        {
            // SPM-98 duo bump — lift a 1-on-1 PRIVATE slot's Capacity to 2 so the extra
            // seat fits the atomic guard, but only when the new total is within the duo
            // cap and no OTHER attendee already holds the second seat.
            if (isPrivate && newQuantity == 2 && session.Capacity < 2)
            {
                var othersSeats = session.CurrentBookings - current;
                if (othersSeats > 0)
                    throw new BusinessRuleException("BOOKING.PRIVATE_DUO_MAX",
                        "This private session is already shared with another client (duo is full).");
                await _sessions.UpdateOneAsync(
                    s => s.Id == sessionId,
                    Builders<CalendarSession>.Update.Set(s => s.Capacity, 2));
                session.Capacity = 2;
            }

            // Atomically claim the extra seats — guards the last-spot race exactly like
            // a fresh add. A failed claim means the class is full for the requested grow.
            if (!await TryClaimSessionCapacityAsync(sessionId, delta))
            {
                var spotsLeft = Math.Max(0, session.Capacity - session.CurrentBookings);
                throw new BusinessRuleException("BOOKING.INSUFFICIENT_CAPACITY",
                    $"Only {spotsLeft} spot{(spotsLeft == 1 ? "" : "s")} remaining — cannot grow this booking to {newQuantity}.");
            }

            if (isCredit)
            {
                // SPM-98 duo upgrade — growing a 1-seat PRIVATE credit booking to 2 seats.
                // The original booking already spent `current` (1) credit from whichever
                // wallet is stamped as att.PackageInstanceId. If the client holds an active
                // Duo Private package, migrate the WHOLE booking onto it: refund the credit
                // already spent back to its exact source wallet, then spend exactly 1 Duo
                // Private credit for the whole 2-person class — instead of just debiting a
                // 2nd Private credit. Falls back to the plain incremental-Private-credit
                // path below when no Duo package is available, or the migration can't be
                // completed safely (e.g. the source wallet is now frozen/expired).
                var migratedToDuo = false;
                if (isPrivate && newQuantity == 2 && !string.IsNullOrWhiteSpace(att.PackageInstanceId))
                {
                    var duoPackages = (await _walletService.GetActivePackagesForClientAsync(att.ClientId, "DUO")).ToList();
                    var duoPrimary = duoPackages.OrderBy(p => p.ExpiryDate ?? DateTime.MaxValue).FirstOrDefault();
                    if (duoPrimary != null)
                    {
                        var restored = await _walletService.AdjustCreditAsync(
                            att.PackageInstanceId, current,
                            "SPM-98 duo upgrade — refunding the original Private credit ahead of migrating to a Duo Private package.");
                        if (restored)
                        {
                            var duoOk = await _walletService.DeductCreditAsync(att.ClientId, "DUO", att.Id!, 1);
                            if (duoOk)
                            {
                                migratedToDuo = true;
                                await _attendances.UpdateOneAsync(a => a.Id == att.Id,
                                    Builders<Attendance>.Update.Set(a => a.PackageInstanceId, duoPrimary.Id));
                                // Keep the in-memory copy in sync — it's what gets returned below.
                                att.PackageInstanceId = duoPrimary.Id;
                            }
                            else
                            {
                                // Race: the Duo package was depleted between the check above and
                                // this deduction. Put the original Private credit back so the
                                // client isn't left worse off, then fall through to the normal path.
                                await _walletService.AdjustCreditAsync(
                                    att.PackageInstanceId, -current,
                                    "SPM-98 duo upgrade — Duo Private deduction failed, reverting to the original Private credit.");
                            }
                        }
                    }
                }

                if (!migratedToDuo)
                {
                    // Debit the additional credits for the extra seats. DeductCreditAsync is
                    // atomic: it returns false with NO partial deduction when the wallet
                    // can't cover `delta`, so we roll the seat claim back and abort.
                    var ok = await _walletService.DeductCreditAsync(
                        att.ClientId, session.Format, "qty-adjust-" + att.Id, delta);
                    if (!ok)
                    {
                        await ReleaseSessionCapacityAsync(sessionId, delta);
                        throw new BusinessRuleException("BOOKING.CREDIT_DEDUCTION_FAILED",
                            "Not enough package credits to add the extra seat(s). Collect the difference another way.");
                    }
                }
            }
        }
        else // delta < 0 — releasing seats
        {
            // Guard: a booking currently funded by a Duo Private credit can't be shrunk here
            // — a Duo credit pays for the whole 2-person class, so a blind partial refund
            // would hand back the full credit while leaving the remaining seat free (a
            // revenue leak). Refuse and point staff at remove-and-re-add instead, mirroring
            // the ALREADY_PAID guard above.
            if (isCredit && isPrivate && newQuantity == 1 && !string.IsNullOrWhiteSpace(att.PackageInstanceId))
            {
                var currentPkg = await _walletService.GetPackageByIdAsync(att.PackageInstanceId);
                if (currentPkg != null && string.Equals(currentPkg.Format, "DUO", StringComparison.OrdinalIgnoreCase))
                    throw new BusinessRuleException("BOOKING.DUO_CREDIT_CANNOT_SHRINK",
                        "This booking is paid with a Duo Private credit, which covers the full 2-person class. Remove and re-add to drop to a single seat.");
            }

            await _sessions.UpdateOneAsync(s => s.Id == sessionId,
                Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, delta));
            await _sessions.UpdateOneAsync(
                s => s.Id == sessionId && s.CurrentBookings < 0,
                Builders<CalendarSession>.Update.Set(s => s.CurrentBookings, 0));
            // Refund the freed seats' credits (ledger-driven partial refund).
            if (isCredit)
                await _walletService.RefundPartialCreditByAttendanceWithTrailAsync(att.Id!, -delta);
        }

        // Persist the new seat count. For a pay-at-studio / unpaid booking, re-snapshot
        // the amount due, duo-aware (mirrors AdminAddStudentAsync) — growing a PRIVATE
        // booking to 2 seats bills the flat duo rate, not 2x the drop-in. Without this,
        // resizing a cash Private booking up to duo (e.g. via "Make it a Duo Class" at
        // checkout) would overcharge the client. Credit bookings stay 0đ due — the
        // wallet already absorbed it (see the migration above).
        var update = Builders<Attendance>.Update.Set(a => a.Quantity, newQuantity);
        decimal? newAmountDue = null;
        if (!isCredit)
        {
            var resizeSettings = await _settingsService.GetAsync();
            newAmountDue = PaymentService.DuoAwareTotal(session.Format, session.DropInPrice ?? 0m, newQuantity, resizeSettings.PrivateDuoPrice);
            update = update.Set(a => a.AmountDueAtStudio, newAmountDue);
        }
        await _attendances.UpdateOneAsync(a => a.Id == att.Id, update);

        // SPM-98 — a decrease that empties a bumped duo PRIVATE restores Capacity to 1.
        if (delta < 0)
            await RestorePrivateCapacityIfEmptyAsync(sessionId);

        // Keep the in-memory copy in sync — it's what gets returned below, and
        // callers (e.g. the admin checkout "Make it a Duo" button) rely on the
        // returned AmountDueAtStudio to re-render the correct amount immediately.
        att.Quantity = newQuantity;
        if (newAmountDue.HasValue) att.AmountDueAtStudio = newAmountDue;
        return att;
    }

    /// <inheritdoc />
    public async Task<InstructorClientProfileDto?> GetAttendeeProfileAsync(string clientId)
    {
        var c = await _clients.Find(x => x.Id == clientId).FirstOrDefaultAsync();
        if (c == null) return null;

        // Visit history: count of checked-in attendances and the most recent one.
        // (Status is stored as "CHECKED_IN"; the roster UI relabels it "ARRIVED".)
        var visited = await _attendances
            .Find(a => a.ClientId == clientId && (a.Status == "CHECKED_IN" || a.Status == "ARRIVED"))
            .ToListAsync();

        DateTime? lastVisit = null;
        if (visited.Count > 0)
        {
            var sessionIds = visited.Where(a => a.CalendarSessionId != null)
                .Select(a => a.CalendarSessionId!).Distinct().ToList();
            var sessions = await _sessions
                .Find(Builders<CalendarSession>.Filter.In(s => s.Id, sessionIds))
                .ToListAsync();
            var now = DateTime.UtcNow;
            lastVisit = sessions.Where(s => s.StartTime <= now)
                .Select(s => (DateTime?)s.StartTime)
                .DefaultIfEmpty(null)
                .Max();
        }

        return new InstructorClientProfileDto
        {
            ClientId = c.Id!,
            Name = c.FullName,
            Email = c.Email,
            Phone = c.FullPhoneNumber,
            MedicalHistory = c.MedicalHistory,
            DateOfBirth = c.DateOfBirth,
            ReferralSource = c.ReferralSource,
            Tags = c.Tags ?? new List<string>(),
            TotalVisits = visited.Count,
            LastVisit = lastVisit,
            MemberSince = c.CreatedAt,
        };
    }

    /// <inheritdoc />
    public async Task<bool> HasClientBookedInstructorAsync(string instructorId, string clientId)
    {
        if (string.IsNullOrWhiteSpace(instructorId) || string.IsNullOrWhiteSpace(clientId)) return false;

        var sessionIds = await _attendances
            .Find(a => a.ClientId == clientId
                    && a.Status != "CANCELLED"
                    && a.Status != "RESCHEDULED"
                    && a.CalendarSessionId != null)
            .Project(a => a.CalendarSessionId!)
            .ToListAsync();
        if (sessionIds.Count == 0) return false;

        return await _sessions
            .Find(Builders<CalendarSession>.Filter.And(
                Builders<CalendarSession>.Filter.In(s => s.Id, sessionIds.Distinct()),
                Builders<CalendarSession>.Filter.Eq(s => s.InstructorId, instructorId)))
            .AnyAsync();
    }

    /// <inheritdoc />
    public async Task<bool> RemoveAttendanceFromSessionAsync(string sessionId, string attendanceId)
    {
        var att = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync();
        if (att == null || att.CalendarSessionId != sessionId) return false;
        return await RemoveAttendanceAsync(attendanceId);
    }

    /// <summary>
    /// SPM-79 — Admin reschedule of an existing booking to a different session.
    /// Mirrors the mechanics of <see cref="CustomerAuthService.RescheduleBookingAsync"/>
    /// (flag the old attendance RESCHEDULED, move CurrentBookings between sessions,
    /// create the new attendance carrying over the original payment/credit, promote
    /// the old session's waitlist, email the customer) but deliberately BYPASSES the
    /// customer cancellation/reschedule policy: no EnableLateReschedule gate, no
    /// monthly cap, no eligible-payment-method check. Admins reschedule freely.
    /// </summary>
    public async Task<object> AdminRescheduleBookingAsync(string attendanceId, string newSessionId)
    {
        await using var gate = await PaymentLock.TakeAsync(_paymentDb, "booking:" + attendanceId);
        await PaymentLock.EnsureMovableAsync(_paymentDb, attendanceId);
        var attendance = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync()
            ?? throw new NotFoundException("BOOKING.NOT_FOUND", "Booking not found.");

        // Must be BOOKED (not already cancelled/rescheduled/checked-in)
        if (attendance.Status != "BOOKED")
            throw new BusinessRuleException("BOOKING.NOT_RESCHEDULABLE",
                $"Cannot reschedule a booking with status '{attendance.Status}'.");

        if (attendance.HasBeenRescheduled)
            throw new BusinessRuleException("BOOKING.ALREADY_RESCHEDULED", "This booking has already been rescheduled.");

        if (string.IsNullOrEmpty(attendance.CalendarSessionId))
            throw new BusinessRuleException("BOOKING.MIGRATED_RECORD",
                "This booking is a migrated historical record and cannot be rescheduled.");

        var originalSession = await _sessions.Find(s => s.Id == attendance.CalendarSessionId).FirstOrDefaultAsync()
            ?? throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Original session not found.");

        var newSession = await _sessions.Find(s => s.Id == newSessionId).FirstOrDefaultAsync()
            ?? throw new NotFoundException("BOOKING.SESSION_NOT_FOUND", "Target session not found.");

        // Format must match (can't reschedule a GROUP into a PRIVATE or vice versa)
        if (originalSession.Format != newSession.Format)
            throw new BusinessRuleException("BOOKING.FORMAT_MISMATCH",
                $"Cannot reschedule from {originalSession.Format} to {newSession.Format}. Formats must match.");

        // The booking may carry multiple seats (duo=2, group=N); move them all.
        var qty = Math.Max(1, attendance.Quantity);

        // Target session must be in the future
        if (newSession.StartTime <= DateTime.UtcNow)
            throw new BusinessRuleException("BOOKING.SESSION_IN_PAST",
                "Cannot reschedule to a session that has already started.");

        // Target session must have capacity — claimed atomically (after all other
        // validations) so a reschedule can't overbook the destination under concurrency.
        if (!await TryClaimSessionCapacityAsync(newSessionId, qty))
            throw new BusinessRuleException("BOOKING.INSUFFICIENT_CAPACITY",
                "The target session is full. Please choose another class.");

        // ── Execute the reschedule (admin: no policy gates) ──

        // 1. Mark original attendance as RESCHEDULED
        await _attendances.UpdateOneAsync(a => a.Id == attendanceId,
            Builders<Attendance>.Update
                .Set(a => a.Status, "RESCHEDULED")
                .Set(a => a.HasBeenRescheduled, true));

        // 2. Decrement original session's CurrentBookings by the full quantity
        var decFilter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Eq(s => s.Id, originalSession.Id),
            Builders<CalendarSession>.Filter.Gte(s => s.CurrentBookings, qty));
        await _sessions.UpdateOneAsync(decFilter,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -qty));

        // 3. Create new attendance on the target session (carries over the original payment/credit)
        var newAttendance = new Attendance
        {
            CalendarSessionId = newSessionId,
            ClientId = attendance.ClientId,
            PackageInstanceId = attendance.PackageInstanceId,
            Status = "BOOKED",
            IsFreeClass = attendance.IsFreeClass,
            CountsTowardsCommission = attendance.CountsTowardsCommission,
            BookedAt = DateTime.UtcNow,
            BookingReference = GenerateBookingReference(),
            ClientName = attendance.ClientName,
            ClientPhone = attendance.ClientPhone,
            ClientEmail = attendance.ClientEmail,
            BookingSource = attendance.BookingSource,
            Goals = attendance.Goals,
            EquipmentType = attendance.EquipmentType,
            PaymentMethod = attendance.PaymentMethod,
            StripePaymentIntentId = attendance.StripePaymentIntentId,
            AmountPaid = attendance.AmountPaid,
            AmountDueAtStudio = attendance.AmountDueAtStudio,
            Quantity = attendance.Quantity,
            RescheduledFromAttendanceId = attendance.Id,
        };
        // Target seat(s) already claimed atomically above; release on insert failure.
        try
        {
            await _attendances.InsertOneAsync(newAttendance);
        }
        catch
        {
            await ReleaseSessionCapacityAsync(newSessionId, qty);
            throw;
        }

        // 4b. SPM-79 — Carry any linked invoice to the new booking. An invoice links to
        // a booking via InvoiceLine.AttendanceId, so re-point every line that pointed at
        // the original attendance to the new attendance's Id (only those lines — never
        // drop or duplicate). This keeps the paid/partial balance attached to the booking
        // the customer is now actually attending, instead of the locked RESCHEDULED row.
        var linkedInvoices = await _invoices.Find(
            Builders<Invoice>.Filter.ElemMatch(i => i.Lines, l => l.AttendanceId == attendanceId)
        ).ToListAsync();
        foreach (var inv in linkedInvoices)
        {
            var changed = false;
            foreach (var line in inv.Lines)
            {
                if (line.AttendanceId == attendanceId)
                {
                    line.AttendanceId = newAttendance.Id;
                    changed = true;
                }
            }
            if (changed)
                await _invoices.ReplaceOneAsync(i => i.Id == inv.Id, inv);
        }

        // 5. Promote waitlist on original session (slot freed up)
        try { await _waitlistService.TryPromoteNextAsync(originalSession.Id!); }
        catch (Exception ex)
        {
            Console.Error.WriteLine(
                $"[SchedulingService] Waitlist promotion after admin reschedule failed for session {originalSession.Id}: {ex.Message}");
        }

        // 6. Send the same confirmation email the customer reschedule flow uses.
        if (!string.IsNullOrWhiteSpace(attendance.ClientEmail))
        {
            _ = _emailService.SendBookingConfirmationAsync(
                attendance.ClientEmail, attendance.ClientName ?? "Customer",
                newAttendance.BookingReference, newSession.ClassName,
                newSession.InstructorName, newSession.StartTime, newSession.Format,
                newSession.EndTime);
        }

        return new
        {
            success = true,
            newAttendanceId = newAttendance.Id,
            newBookingReference = newAttendance.BookingReference,
            newClassName = newSession.ClassName,
            newStartTime = newSession.StartTime,
            newInstructorName = newSession.InstructorName,
            message = $"Rescheduled to {newSession.ClassName} on {StudioTime.Local(newSession.StartTime):ddd dd MMM, hh:mm tt}."
        };
    }

    // ── Helpers ─────────────────────────────────────────────────

    private static string ClassFormatLabel(string? format) => (format?.ToUpperInvariant()) switch
    {
        "GROUP" => "Group Class",
        "MAT"   => "Mat Group Class",
        "PRIVATE" => "Private Session",
        "DUO"   => "Duo Private Session",
        _ => "Class Session",
    };

    private static string GenerateBookingReference()
    {
        var datePart = DateTime.UtcNow.ToString("yyMMdd");
        var randomPart = Random.Shared.Next(1000, 9999);
        return $"SP-{datePart}-{randomPart}";
    }

    // ── Class Blueprint admin CRUD (Phase 8) ────────────────────

    public async Task<IEnumerable<ClassBlueprint>> GetAllBlueprintsAsync()
    {
        return await _blueprints.Find(_ => true).SortBy(b => b.ClassName).ToListAsync();
    }

    public async Task<ClassBlueprint> CreateBlueprintAsync(ClassBlueprint blueprint)
    {
        NormalizeBlueprintEquipment(blueprint);
        blueprint.CreatedAt = DateTime.UtcNow;
        blueprint.UpdatedAt = DateTime.UtcNow;
        await _blueprints.InsertOneAsync(blueprint);
        return blueprint;
    }

    /// <summary>
    /// SPM-71 — Keeps the multi-equipment lists and the legacy singular fields
    /// consistent on save. If the form sent a list, the singular
    /// <see cref="ClassBlueprint.EquipmentId"/> / <see cref="ClassBlueprint.EquipmentType"/>
    /// are (re)derived from the FIRST entry for backward compatibility. If only the
    /// singular was sent (old caller), the lists are seeded from it so future reads
    /// always have the list form. Blank id placeholders become null.
    /// </summary>
    private static void NormalizeBlueprintEquipment(ClassBlueprint blueprint)
    {
        var ids = (blueprint.EquipmentIds ?? new List<string>());
        var names = (blueprint.EquipmentTypes ?? new List<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();

        if (names.Count > 0)
        {
            blueprint.EquipmentTypes = names;
            // Keep ids parallel to names; drop blank/placeholder ids to null-equivalents.
            blueprint.EquipmentIds = ids.Take(names.Count).ToList();

            // Legacy singular = FIRST entry.
            blueprint.EquipmentType = names[0];
            var firstId = blueprint.EquipmentIds.Count > 0 ? blueprint.EquipmentIds[0] : null;
            blueprint.EquipmentId = string.IsNullOrWhiteSpace(firstId) ? null : firstId;
        }
        else if (!string.IsNullOrWhiteSpace(blueprint.EquipmentType))
        {
            // Old caller sent only the singular — seed the list form from it.
            blueprint.EquipmentTypes = new List<string> { blueprint.EquipmentType! };
            blueprint.EquipmentIds = string.IsNullOrWhiteSpace(blueprint.EquipmentId)
                ? new List<string>()
                : new List<string> { blueprint.EquipmentId! };
        }
        else
        {
            blueprint.EquipmentTypes = new List<string>();
            blueprint.EquipmentIds = new List<string>();
            blueprint.EquipmentType = null;
            blueprint.EquipmentId = null;
        }
    }

    public async Task<bool> UpdateBlueprintAsync(string id, ClassBlueprint blueprint)
    {
        // Hydrate server-managed fields from the existing document so a
        // PUT from the admin form (which never carries the hero image URL or
        // the original CreatedAt) cannot wipe them.
        //
        // This mirrors the defensive pattern in ClientController.Update
        // and shields us from the classic save-after-upload race:
        //
        //   1. user uploads class-image → MediaController writes ImageUrl
        //   2. user clicks Save         → blueprint form PUTs the entity
        //                                without the image field
        //   3. without this hydration  → ReplaceOne sets ImageUrl = null,
        //                                silently clobbering step 1
        var existing = await _blueprints.Find(b => b.Id == id).FirstOrDefaultAsync();
        if (existing is null) return false;

        // SPM-71 — keep the multi-equipment lists + legacy singular consistent.
        NormalizeBlueprintEquipment(blueprint);

        blueprint.Id        = id;
        blueprint.CreatedAt = existing.CreatedAt;
        blueprint.UpdatedAt = DateTime.UtcNow;

        // Only carry forward the hero image URL when the inbound payload did
        // not explicitly set one. To clear it, call MediaController.DeleteClassImage
        // which calls UpdateBlueprintImageAsync directly.
        blueprint.ImageUrl = string.IsNullOrWhiteSpace(blueprint.ImageUrl) ? existing.ImageUrl : blueprint.ImageUrl;

        // Preserve the admin-set "featured" flag — the form doesn't carry it,
        // so the JSON-deserialised default (false) would clobber a true value.
        // The dedicated PATCH /featured endpoint mutates this atomically.
        blueprint.IsFeatured = existing.IsFeatured;

        var result = await _blueprints.ReplaceOneAsync(b => b.Id == id, blueprint);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> DeleteBlueprintAsync(string id)
    {
        var result = await _blueprints.DeleteOneAsync(b => b.Id == id);
        return result.DeletedCount > 0;
    }

    public async Task<bool> UpdateBlueprintImageAsync(string id, string field, string? url)
    {
        UpdateDefinition<ClassBlueprint> update = field switch
        {
            "image" => Builders<ClassBlueprint>.Update.Set(b => b.ImageUrl, url),
            _ => throw new ArgumentException($"Unknown image field '{field}'", nameof(field)),
        };
        update = update.Set(b => b.UpdatedAt, DateTime.UtcNow);

        var result = await _blueprints.UpdateOneAsync(b => b.Id == id, update);

        // SPM-73: the hero-image path used to write only the blueprint's ImageUrl,
        // leaving already-materialised future sessions with the stale image.
        // Propagate the new ImageUrl (or null on delete) to the blueprint's future
        // sessions using the SAME gating SyncBlueprintSessionsAsync applies
        // (future, non-cancelled, skip MANUAL/FREELANCE/BLOCK/OVERRIDE origins).
        // This is a TARGETED update of ImageUrl ONLY — DropInPrice and every other
        // denormalised field are deliberately left untouched so historical pricing
        // on existing sessions is preserved (owner decision).
        if (field == "image")
        {
            var fromUtc = DateTime.UtcNow;
            var sb = Builders<CalendarSession>.Filter;
            var sessionFilter = sb.And(
                sb.Eq(s => s.ClassBlueprintId, id),
                sb.Gte(s => s.StartTime, fromUtc),
                sb.Ne(s => s.Status, "CANCELLED"),
                sb.Ne(s => s.Origin, "MANUAL"),
                sb.Ne(s => s.Origin, "FREELANCE"),
                sb.Ne(s => s.Origin, "BLOCK"),
                sb.Ne(s => s.Origin, "OVERRIDE")
            );

            var sessionUpdate = Builders<CalendarSession>.Update
                .Set(s => s.ImageUrl, url)
                .Set(s => s.UpdatedAt, DateTime.UtcNow);

            await _sessions.UpdateManyAsync(sessionFilter, sessionUpdate);
        }

        return result.ModifiedCount > 0;
    }

    public async Task<IEnumerable<ClassBlueprint>> GetFeaturedBlueprintsAsync()
    {
        return await _blueprints.Find(b => b.IsFeatured)
            .SortBy(b => b.ClassName)
            .ToListAsync();
    }

    public async Task<bool> SetBlueprintFeaturedAsync(string id, bool isFeatured)
    {
        var update = Builders<ClassBlueprint>.Update
            .Set(b => b.IsFeatured, isFeatured)
            .Set(b => b.UpdatedAt, DateTime.UtcNow);
        var result = await _blueprints.UpdateOneAsync(b => b.Id == id, update);
        return result.ModifiedCount > 0;
    }

    /// <summary>
    /// Per-client booking history for the admin client-profile page.
    /// Single Attendance round-trip + batched session lookup so the response
    /// size scales with the limit rather than N queries.
    ///
    /// <para>
    /// The session lookup is best-effort — historical attendances imported
    /// from the old sheet (P1-S10) have a null <c>CalendarSessionId</c>, in
    /// which case we fall back to the denormalised <c>ClientName</c> /
    /// <c>BookedAt</c> on the attendance row. Format and instructor name
    /// come from <see cref="CalendarSession"/> denormalised fields (no Staff
    /// join needed for the row itself; the photo URL is only fetched if the
    /// denormalised one is missing).
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<ClientBookingHistoryRow>> GetBookingHistoryForClientAsync(
        string clientId, int limit = 50, bool includeCancelled = false, int offset = 0)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return Array.Empty<ClientBookingHistoryRow>();
        if (limit <= 0) limit = 50;
        if (limit > 200) limit = 200;
        if (offset < 0) offset = 0;

        // Newest-first lookup on the client's attendances.
        // SPM-79 — RESCHEDULED bookings are always excluded: the seat/payment was moved
        // to the new booking, so the rescheduled-away row must not appear as the client's
        // (unpaid) booking in POS, regardless of the includeCancelled toggle.
        var attendanceFilter = Builders<Attendance>.Filter.Eq(a => a.ClientId, clientId)
            & Builders<Attendance>.Filter.Ne(a => a.Status, "RESCHEDULED");
        if (!includeCancelled)
        {
            attendanceFilter &= Builders<Attendance>.Filter.Ne(a => a.Status, "CANCELLED");
        }
        var attendances = await _attendances
            .Find(attendanceFilter)
            .SortByDescending(a => a.BookedAt)
            .Skip(offset)
            .Limit(limit)
            .ToListAsync();

        if (attendances.Count == 0) return Array.Empty<ClientBookingHistoryRow>();

        // Batch session lookup — one round-trip for every session referenced.
        var sessionIds = attendances
            .Where(a => !string.IsNullOrWhiteSpace(a.CalendarSessionId))
            .Select(a => a.CalendarSessionId!)
            .Distinct()
            .ToList();

        var sessions = sessionIds.Count == 0
            ? new Dictionary<string, CalendarSession>()
            : (await _sessions
                    .Find(Builders<CalendarSession>.Filter.In(s => s.Id, sessionIds))
                    .ToListAsync())
                .ToDictionary(s => s.Id!, s => s);

        var rows = new List<ClientBookingHistoryRow>(attendances.Count);
        foreach (var att in attendances)
        {
            CalendarSession? sess = null;
            if (!string.IsNullOrWhiteSpace(att.CalendarSessionId))
            {
                sessions.TryGetValue(att.CalendarSessionId, out sess);
            }

            rows.Add(new ClientBookingHistoryRow(
                AttendanceId: att.Id ?? string.Empty,
                CalendarSessionId: att.CalendarSessionId,
                BookedAt: att.BookedAt,
                SessionStartTime: sess?.StartTime,
                SessionEndTime: sess?.EndTime,
                ClassName: sess?.ClassName,
                Format: sess?.Format,
                InstructorName: sess?.InstructorName,
                InstructorPhotoUrl: sess?.InstructorPhotoUrl,
                Status: att.Status,
                BookingReference: string.IsNullOrWhiteSpace(att.BookingReference) ? null : att.BookingReference,
                PaymentMethod: att.PaymentMethod,
                AmountPaid: att.AmountPaid,
                AmountDueAtStudio: att.AmountDueAtStudio,
                IsFreeClass: att.IsFreeClass,
                Quantity: att.Quantity > 0 ? att.Quantity : 1));
        }

        return rows;
    }

    // ── V2: Blueprint-Driven Materialisation ──────────────────────────────

    /// <summary>Asia/Ho_Chi_Minh timezone for studio-local time calculations.</summary>
    private static readonly TimeZoneInfo StudioTz =
        TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows()
            ? "SE Asia Standard Time"
            : "Asia/Ho_Chi_Minh");

    /// <summary>
    /// SPM-71 — Resolves the ordered list of equipment NAMES to denormalise onto a
    /// CalendarSession from a blueprint. New blueprints carry a multi-value
    /// <see cref="ClassBlueprint.EquipmentTypes"/>; old documents only have the
    /// singular <see cref="ClassBlueprint.EquipmentType"/>, which we treat as a
    /// single-element list for backward compatibility. Blank entries are dropped.
    /// </summary>
    private static List<string> ResolveEquipmentTypes(ClassBlueprint blueprint)
    {
        var names = (blueprint.EquipmentTypes ?? new List<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();

        if (names.Count == 0 && !string.IsNullOrWhiteSpace(blueprint.EquipmentType))
            names.Add(blueprint.EquipmentType!);

        return names;
    }

    public async Task<int> MaterialiseFromBlueprintAsync(string blueprintId, int horizonDays, DateTime nowUtc)
    {
        var bp = await _blueprints.Find(b => b.Id == blueprintId).FirstOrDefaultAsync();
        if (bp == null || !bp.IsActive || bp.WeeklySlots == null || bp.WeeklySlots.Count == 0)
            return 0;

        var config = await _settingsService.GetScheduleConfigAsync();
        return await MaterialiseBlueprintInternal(bp, config, horizonDays, nowUtc);
    }

    public async Task<(int BlueprintsProcessed, int SessionsCreated)> MaterialiseAllBlueprintsAsync(int horizonDays, DateTime nowUtc)
    {
        var blueprints = await _blueprints
            .Find(b => b.IsActive)
            .ToListAsync();

        var config = await _settingsService.GetScheduleConfigAsync();
        var totalCreated = 0;

        foreach (var bp in blueprints)
        {
            if (bp.WeeklySlots == null || bp.WeeklySlots.Count == 0) continue;
            totalCreated += await MaterialiseBlueprintInternal(bp, config, horizonDays, nowUtc);
        }

        return (blueprints.Count, totalCreated);
    }

    /// <summary>
    /// Core materialisation logic for a single blueprint. Iterates each WeeklySlot,
    /// walks every occurrence in the [now, now+horizon] window, checks holidays/
    /// exceptions/validity, and inserts CalendarSession rows idempotently.
    /// </summary>
    // ── Operating Hours Helper ─────────────────────────────────────────────

    /// <summary>
    /// Returns true if the given studio-local slot time + duration fits entirely
    /// within the allowed operating windows. Supports both single-window
    /// (Open/Close) and multi-window (Windows list) modes.
    /// </summary>
    private static bool IsWithinOperatingHours(DayHours hours, TimeSpan slotTime, int durationMinutes)
    {
        var slotEnd = slotTime.Add(TimeSpan.FromMinutes(durationMinutes));

        // Multi-window mode: slot must fit entirely within at least one window
        if (hours.Windows is { Count: > 0 })
        {
            return hours.Windows.Any(w =>
            {
                if (!TimeSpan.TryParseExact(w.Open, @"hh\:mm", null, out var wOpen) ||
                    !TimeSpan.TryParseExact(w.Close, @"hh\:mm", null, out var wClose))
                    return false;
                return slotTime >= wOpen && slotEnd <= wClose;
            });
        }

        // Single-window fallback (V2 backward-compat)
        if (!TimeSpan.TryParseExact(hours.Open, @"hh\:mm", null, out var open) ||
            !TimeSpan.TryParseExact(hours.Close, @"hh\:mm", null, out var close))
            return true; // malformed config → allow (fail-open)

        return slotTime >= open && slotEnd <= close;
    }

    /// <summary>
    /// Resolves the effective <see cref="DayHours"/> for a given date, checking
    /// DateOverrides first, then falling back to WeeklyHours.
    /// Returns null if the studio/tier is closed on that day.
    /// </summary>
    private static DayHours? ResolveHoursForDate(
        Dictionary<int, DayHours>? weeklyHours,
        List<DateOverride>? dateOverrides,
        DateOnly date)
    {
        // Check date overrides first (they take precedence)
        var overr = dateOverrides?.FirstOrDefault(o => o.Date == date.ToString("yyyy-MM-dd"));
        if (overr != null)
        {
            return new DayHours
            {
                Open = overr.Open,
                Close = overr.Close,
                Windows = overr.Windows
            };
        }

        // Fall back to weekly hours
        if (weeklyHours == null || weeklyHours.Count == 0)
            return null; // no hours configured → don't restrict

        var dayKey = (int)date.DayOfWeek;
        return weeklyHours.TryGetValue(dayKey, out var hours) ? hours : null;
    }

    // ── V2: Blueprint Session Sync (Update Existing Future Sessions) ──────

    /// <inheritdoc/>
    public async Task<BlueprintSyncResult> SyncBlueprintSessionsAsync(
        string blueprintId,
        ClassBlueprint blueprint,
        BlueprintSyncOptions options)
    {
        var result = new BlueprintSyncResult();
        var fromUtc = options.FromUtc ?? DateTime.UtcNow;

        // Build filter: only this blueprint, only future (or present), only non-cancelled
        var fb = Builders<CalendarSession>.Filter;
        var filter = fb.And(
            fb.Eq(s => s.ClassBlueprintId, blueprintId),
            fb.Gte(s => s.StartTime, fromUtc),
            fb.Ne(s => s.Status, "CANCELLED"),
            // MANUAL sessions are NEVER touched
            fb.Ne(s => s.Origin, "MANUAL"),
            fb.Ne(s => s.Origin, "FREELANCE"),
            fb.Ne(s => s.Origin, "BLOCK")
        );

        // If not including overrides, exclude them too
        if (!options.IncludeOverrides)
            filter = fb.And(filter, fb.Ne(s => s.Origin, "OVERRIDE"));

        var sessions = await _sessions.Find(filter).ToListAsync();

        if (sessions.Count == 0)
            return result;

        // Pre-resolve instructor names/photos for the new blueprint config
        var defaultInstructorName = blueprint.DefaultInstructorName ?? "";
        string? defaultInstructorPhoto = null;
        if (!string.IsNullOrWhiteSpace(blueprint.DefaultInstructorId))
        {
            var staffMember = await _staff
                .Find(s => s.Id == blueprint.DefaultInstructorId)
                .FirstOrDefaultAsync();
            if (string.IsNullOrWhiteSpace(defaultInstructorName))
                defaultInstructorName = staffMember?.Name ?? "";
            defaultInstructorPhoto = staffMember?.PhotoUrl;
        }

        // SPM-71 — resolve the equipment NAME list once (treats old singular as [singular]).
        var equipmentTypes = ResolveEquipmentTypes(blueprint);
        var equipmentTypeSingular = equipmentTypes.Count > 0 ? equipmentTypes[0] : blueprint.EquipmentType;

        // Build a lookup: DayOfWeek → list of new WeeklySlots for that day
        // This is what we match against per-session to find the "new" slot definition.
        var slotsByDay = (blueprint.WeeklySlots ?? new())
            .GroupBy(s => s.DayOfWeek)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var session in sessions)
        {
            // Convert session UTC start to studio-local to extract day-of-week + time
            var localStart = TimeZoneInfo.ConvertTimeFromUtc(session.StartTime, StudioTz);
            var sessionDay = localStart.DayOfWeek;
            var sessionTimeStr = localStart.ToString("HH:mm");

            // Try to find a matching new slot
            slotsByDay.TryGetValue(sessionDay, out var daySlots);
            daySlots ??= new();

            // Determine new start/end times
            DateTime newUtcStart = session.StartTime;
            DateTime newUtcEnd = session.EndTime;

            if (daySlots.Count == 1)
            {
                // Only one slot on that day — use its time (may have changed)
                var slot = daySlots[0];
                if (TimeSpan.TryParseExact(slot.TimeOfDay, @"hh\:mm", null, out var newTime))
                {
                    var newLocalDateTime = localStart.Date.Add(newTime);
                    newUtcStart = TimeZoneInfo.ConvertTimeToUtc(newLocalDateTime, StudioTz);
                    newUtcEnd = newUtcStart.AddMinutes(blueprint.DurationMinutes);
                }
            }
            else if (daySlots.Count > 1)
            {
                // Multiple slots on the same day — try exact time match first
                var exactMatch = daySlots.FirstOrDefault(s => s.TimeOfDay == sessionTimeStr);
                var slot = exactMatch ?? daySlots[0]; // fall back to first if ambiguous
                if (exactMatch == null)
                {
                    // Ambiguous: keep existing time, just update other fields
                }
                else if (TimeSpan.TryParseExact(slot.TimeOfDay, @"hh\:mm", null, out var newTime))
                {
                    var newLocalDateTime = localStart.Date.Add(newTime);
                    newUtcStart = TimeZoneInfo.ConvertTimeToUtc(newLocalDateTime, StudioTz);
                    newUtcEnd = newUtcStart.AddMinutes(blueprint.DurationMinutes);
                }
            }
            // If daySlots.Count == 0 the slot was removed for that day — keep time, update other fields

            // Resolve per-slot instructor override if slot found.
            // SPM-122 — InstructorId is [BsonRepresentation(ObjectId)]: coerce
            // empty/whitespace to NULL so a blueprint with no default instructor
            // doesn't write "" and throw a BsonSerializationException.
            string? resolvedInstructorId = string.IsNullOrWhiteSpace(blueprint.DefaultInstructorId)
                ? null : blueprint.DefaultInstructorId;
            string resolvedInstructorName = defaultInstructorName;
            string? resolvedInstructorPhoto = defaultInstructorPhoto;

            WeeklySlot? matchedSlot = null;
            if (daySlots.Count == 1)
                matchedSlot = daySlots[0];
            else if (daySlots.Count > 1)
                matchedSlot = daySlots.FirstOrDefault(s => s.TimeOfDay == sessionTimeStr) ?? daySlots[0];

            if (matchedSlot != null)
            {
                if (!string.IsNullOrWhiteSpace(matchedSlot.InstructorOverride))
                {
                    resolvedInstructorId = matchedSlot.InstructorOverride;
                    resolvedInstructorName = matchedSlot.InstructorOverrideName ?? defaultInstructorName;
                    if (matchedSlot.InstructorOverride != blueprint.DefaultInstructorId)
                    {
                        var overrideStaff = await _staff
                            .Find(s => s.Id == matchedSlot.InstructorOverride)
                            .FirstOrDefaultAsync();
                        resolvedInstructorPhoto = overrideStaff?.PhotoUrl;
                    }
                }
                var newCapacity = matchedSlot.CapacityOverride ?? blueprint.DefaultCapacity;

                var updateDef = Builders<CalendarSession>.Update
                    .Set(s => s.StartTime, newUtcStart)
                    .Set(s => s.EndTime, newUtcEnd)
                    .Set(s => s.ClassName, blueprint.ClassName)
                    .Set(s => s.Format, blueprint.Format)
                    .Set(s => s.FocusArea, blueprint.FocusArea)
                    .Set(s => s.DifficultyLevel, blueprint.DifficultyLevel)
                    .Set(s => s.Capacity, newCapacity)
                    .Set(s => s.DropInPrice, blueprint.DropInPrice)
                    .Set(s => s.EquipmentTypes, equipmentTypes)
                    .Set(s => s.EquipmentType, equipmentTypeSingular)
                    .Set(s => s.ImageUrl, blueprint.ImageUrl ?? session.ImageUrl)
                    .Set(s => s.Tags, blueprint.Tags ?? new())
                    .Set(s => s.InstructorId, resolvedInstructorId)
                    .Set(s => s.InstructorName, resolvedInstructorName)
                    .Set(s => s.InstructorPhotoUrl, resolvedInstructorPhoto)
                    .Set(s => s.IsFreelance, blueprint.IsFreelance)
                    .Set(s => s.UpdatedAt, DateTime.UtcNow);

                var upRes = await _sessions.UpdateOneAsync(s => s.Id == session.Id, updateDef);
                if (upRes.ModifiedCount > 0)
                    result.SessionsUpdated++;
                else
                    result.SessionsSkipped++;
            }
            else
            {
                // Slot removed for this day — only update pricing and identity fields, preserve time
                var updateDef = Builders<CalendarSession>.Update
                    .Set(s => s.ClassName, blueprint.ClassName)
                    .Set(s => s.Format, blueprint.Format)
                    .Set(s => s.FocusArea, blueprint.FocusArea)
                    .Set(s => s.DifficultyLevel, blueprint.DifficultyLevel)
                    .Set(s => s.DropInPrice, blueprint.DropInPrice)
                    .Set(s => s.EquipmentTypes, equipmentTypes)
                    .Set(s => s.EquipmentType, equipmentTypeSingular)
                    .Set(s => s.ImageUrl, blueprint.ImageUrl ?? session.ImageUrl)
                    .Set(s => s.Tags, blueprint.Tags ?? new())
                    .Set(s => s.IsFreelance, blueprint.IsFreelance)
                    .Set(s => s.UpdatedAt, DateTime.UtcNow);

                var upRes = await _sessions.UpdateOneAsync(s => s.Id == session.Id, updateDef);
                if (upRes.ModifiedCount > 0)
                    result.SessionsUpdated++;
                else
                    result.SessionsSkipped++;
            }
        }

        return result;
    }

    // ── V2: Blueprint-Driven Materialisation ──────────────────────────────

    /// <summary>
    /// Core materialisation logic for a single blueprint. Iterates each WeeklySlot,
    /// walks every occurrence in the [now, now+horizon] window, checks holidays,
    /// exceptions, validity, and company operating hours, then inserts
    /// CalendarSession rows idempotently.
    /// </summary>
    private async Task<int> MaterialiseBlueprintInternal(
        ClassBlueprint bp,
        CompanyScheduleConfig config,
        int horizonDays,
        DateTime nowUtc)
    {
        var created = 0;
        var holidayDates = new HashSet<string>(
            config.Holidays?.Select(h => h.Date) ?? Enumerable.Empty<string>());
        var exceptionDates = new HashSet<string>(
            bp.ExceptionDates ?? Enumerable.Empty<string>());

        // Parse validity window
        DateOnly? validFrom = null, validTo = null;
        if (!string.IsNullOrWhiteSpace(bp.ValidFrom) &&
            DateOnly.TryParseExact(bp.ValidFrom, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var vf))
            validFrom = vf;
        if (!string.IsNullOrWhiteSpace(bp.ValidTo) &&
            DateOnly.TryParseExact(bp.ValidTo, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var vt))
            validTo = vt;

        // Resolve default instructor name + photo once
        var defaultInstructorName = bp.DefaultInstructorName ?? "";
        string? defaultInstructorPhoto = null;
        if (!string.IsNullOrWhiteSpace(bp.DefaultInstructorId))
        {
            var staff = await _staff.Find(s => s.Id == bp.DefaultInstructorId).FirstOrDefaultAsync();
            if (string.IsNullOrWhiteSpace(defaultInstructorName))
                defaultInstructorName = staff?.Name ?? "";
            defaultInstructorPhoto = staff?.PhotoUrl;
        }

        // SPM-71 — resolve the equipment NAME list once (treats old singular as [singular]).
        var equipmentTypes = ResolveEquipmentTypes(bp);

        var startDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, StudioTz));
        var endDate = startDate.AddDays(horizonDays);

        foreach (var slot in bp.WeeklySlots)
        {
            // Parse slot time
            if (!TimeSpan.TryParseExact(slot.TimeOfDay, @"hh\:mm", null, out var slotTime))
                continue;

            // Walk every occurrence of this day-of-week in the window
            var current = startDate;
            while (current <= endDate)
            {
                if (current.DayOfWeek == slot.DayOfWeek)
                {
                    var dateStr = current.ToString("yyyy-MM-dd");

                    // ── Skip checks ──
                    if (holidayDates.Contains(dateStr)) { current = current.AddDays(1); continue; }
                    if (exceptionDates.Contains(dateStr)) { current = current.AddDays(1); continue; }
                    if (validFrom.HasValue && current < validFrom.Value) { current = current.AddDays(1); continue; }
                    if (validTo.HasValue && current > validTo.Value) { current = current.AddDays(1); continue; }

                    // ── Company operating hours ──
                    var companyHours = ResolveHoursForDate(
                        config.WeeklyHours, config.DateOverrides, current);

                    // If WeeklyHours is configured and this day is missing → studio closed
                    if (config.WeeklyHours?.Count > 0 && companyHours == null)
                    { current = current.AddDays(1); continue; }

                    // If company hours exist, check the slot fits within them
                    if (companyHours != null &&
                        !IsWithinOperatingHours(companyHours, slotTime, bp.DurationMinutes))
                    { current = current.AddDays(1); continue; }

                    // ── All checks passed → create session ──

                    // Calculate UTC start/end times
                    var localDateTime = current.ToDateTime(new TimeOnly(slotTime.Hours, slotTime.Minutes));
                    var utcStart = TimeZoneInfo.ConvertTimeToUtc(localDateTime, StudioTz);
                    var utcEnd = utcStart.AddMinutes(bp.DurationMinutes);

                    // Idempotency check: does a session already exist for this blueprint + date?
                    var existingFilter = Builders<CalendarSession>.Filter.And(
                        Builders<CalendarSession>.Filter.Eq(s => s.ClassBlueprintId, bp.Id),
                        Builders<CalendarSession>.Filter.Eq(s => s.StartTime, utcStart),
                        Builders<CalendarSession>.Filter.Ne(s => s.Status, "CANCELLED")
                    );
                    var exists = await _sessions.Find(existingFilter).AnyAsync();
                    if (!exists)
                    {
                        // Resolve instructor for this slot.
                        // SPM-122 — InstructorId is [BsonRepresentation(ObjectId)]: coerce
                        // empty/whitespace to NULL (instead of "") so a slot/blueprint with
                        // no instructor doesn't throw a BsonSerializationException on insert.
                        var rawInstructorId = slot.InstructorOverride ?? bp.DefaultInstructorId;
                        string? instructorId = string.IsNullOrWhiteSpace(rawInstructorId) ? null : rawInstructorId;
                        var instructorName = slot.InstructorOverrideName ?? defaultInstructorName;

                        // M1: Resolve instructor photo for public booking display
                        var instructorPhoto = defaultInstructorPhoto;
                        if (!string.IsNullOrWhiteSpace(slot.InstructorOverride) &&
                            slot.InstructorOverride != bp.DefaultInstructorId)
                        {
                            var overrideStaff = await _staff.Find(s => s.Id == slot.InstructorOverride).FirstOrDefaultAsync();
                            instructorPhoto = overrideStaff?.PhotoUrl;
                        }

                        var session = new CalendarSession
                        {
                            ClassBlueprintId = bp.Id!,
                            InstructorId = instructorId,
                            InstructorName = instructorName,
                            InstructorPhotoUrl = instructorPhoto,
                            StartTime = utcStart,
                            EndTime = utcEnd,
                            Capacity = slot.CapacityOverride ?? bp.DefaultCapacity,
                            CurrentBookings = 0,
                            Status = "SCHEDULED",
                            ClassName = bp.ClassName,
                            FocusArea = bp.FocusArea,
                            DifficultyLevel = bp.DifficultyLevel,
                            Format = bp.Format,
                            // SPM-71 — denormalise the full equipment list; keep
                            // the legacy singular = first entry for back-compat.
                            EquipmentTypes = equipmentTypes,
                            EquipmentType = equipmentTypes.Count > 0 ? equipmentTypes[0] : bp.EquipmentType,
                            ImageUrl = bp.ImageUrl,
                            Tags = bp.Tags ?? new List<string>(),
                            Origin = "MATERIALISED",
                            DropInPrice = bp.DropInPrice,
                            IsFreelance = bp.IsFreelance,
                            // SPM-91 — inherit public visibility from the blueprint default.
                            IsPublic = bp.DefaultIsPublic,
                            CreatedAt = DateTime.UtcNow,
                        };

                        await _sessions.InsertOneAsync(session);
                        created++;
                    }
                }
                current = current.AddDays(1);
            }
        }

        return created;
    }

    // ── V2: Calendar Operations ───────────────────────────────────────────

    public async Task<CalendarSession> CreateManualSessionAsync(CalendarSession session)
    {
        session.Origin = "MANUAL";
        session.CreatedAt = DateTime.UtcNow;

        // A manual session must inherit its BASE / general settings from the parent
        // blueprint so it can never drift from it (owner decision): only the SCHEDULE
        // — StartTime/EndTime/Capacity and the chosen instructor — comes from the
        // request; every general field (name, focus, difficulty, format, equipment,
        // image, tags, drop-in price, freelance flag, public-visibility default) is
        // copied from the blueprint, mirroring MaterialiseBlueprintInternal so a
        // manual session is indistinguishable from a materialised one.
        if (!string.IsNullOrWhiteSpace(session.ClassBlueprintId))
        {
            var bp = await _blueprints.Find(b => b.Id == session.ClassBlueprintId).FirstOrDefaultAsync();
            if (bp != null)
            {
                session.ClassName       = bp.ClassName;
                session.FocusArea       = bp.FocusArea;
                session.DifficultyLevel = bp.DifficultyLevel;
                session.Format          = bp.Format;

                // SPM-71 — denormalise the full equipment list; keep the legacy
                // singular = first entry for back-compat (treats old singular as [singular]).
                var equipmentTypes      = ResolveEquipmentTypes(bp);
                session.EquipmentTypes  = equipmentTypes;
                session.EquipmentType   = equipmentTypes.Count > 0 ? equipmentTypes[0] : bp.EquipmentType;

                session.ImageUrl        = bp.ImageUrl;
                session.Tags            = bp.Tags ?? new List<string>();
                session.DropInPrice     = bp.DropInPrice;
                session.IsFreelance     = bp.IsFreelance;
                // SPM-91 — visibility default comes from the blueprint; admins can flip
                // an individual session via the Edit Session modal afterwards.
                session.IsPublic        = bp.DefaultIsPublic;

                // Schedule-specific: keep the request's capacity, falling back to the
                // blueprint default when none was supplied.
                if (session.Capacity <= 0) session.Capacity = bp.DefaultCapacity;

                // Instructor: keep the chosen one; fall back to the blueprint default.
                if (string.IsNullOrWhiteSpace(session.InstructorId))
                {
                    // SPM-122 — InstructorId is [BsonRepresentation(ObjectId)]: coerce
                    // empty/whitespace to NULL (not "") to avoid a BsonSerializationException
                    // when the blueprint has no default instructor.
                    session.InstructorId   = string.IsNullOrWhiteSpace(bp.DefaultInstructorId)
                        ? null : bp.DefaultInstructorId;
                    session.InstructorName = bp.DefaultInstructorName ?? session.InstructorName;
                }
                // The manual form doesn't send the instructor photo — resolve it (and
                // the name, if missing) so the public booking card renders correctly.
                if (!string.IsNullOrWhiteSpace(session.InstructorId) &&
                    string.IsNullOrWhiteSpace(session.InstructorPhotoUrl))
                {
                    var staff = await _staff.Find(s => s.Id == session.InstructorId).FirstOrDefaultAsync();
                    session.InstructorPhotoUrl = staff?.PhotoUrl;
                    if (string.IsNullOrWhiteSpace(session.InstructorName))
                        session.InstructorName = staff?.Name ?? session.InstructorName;
                }
            }
        }

        await PopulateFreelanceSessionMetadataAsync(session);

        // SPM-70 — reject a class that would overlap an existing block.
        await EnsureNoBlockConflictForClassAsync(session);
        await _sessions.InsertOneAsync(session);
        return session;
    }

    public async Task<bool> OverrideSessionAsync(string sessionId, CalendarSession updated, string? note)
    {
        // SPM-87 — load the existing session FIRST so we can detect an
        // instructor re-assignment (old vs new InstructorId) after the save.
        var existing = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();

        // SPM-122 — InstructorId is [BsonRepresentation(ObjectId)]; an empty string can't
        // serialize as an ObjectId (this path is reused by SPM-106 instructor transfer).
        // Normalize blank -> null before the Set().
        updated.InstructorId = string.IsNullOrWhiteSpace(updated.InstructorId) ? null : updated.InstructorId;

        var updateDef = Builders<CalendarSession>.Update
            .Set(s => s.InstructorId, updated.InstructorId)
            .Set(s => s.InstructorName, updated.InstructorName)
            .Set(s => s.ClassName, updated.ClassName)
            .Set(s => s.FocusArea, updated.FocusArea)
            .Set(s => s.DifficultyLevel, updated.DifficultyLevel)
            .Set(s => s.Capacity, updated.Capacity)
            .Set(s => s.StartTime, updated.StartTime)
            .Set(s => s.EndTime, updated.EndTime)
            .Set(s => s.Origin, "OVERRIDE")
            .Set(s => s.IsOverride, true)
            .Set(s => s.OverrideNote, note)
            // SPM-91 — persist the per-session public-visibility override. The
            // controller resolves the value (request value, else the session's
            // current value) before calling, so this is always the intended state.
            .Set(s => s.IsPublic, updated.IsPublic)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);

        // Apply status override only when explicitly provided.
        // If the new status is CANCELLED, delegate to CancelSessionAsync so that
        // attendances are cancelled and credits are refunded — just setting the
        // session Status field leaves bookings stuck as BOOKED with credits deducted.
        if (string.Equals(updated.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase))
        {
            // Save all non-status field changes first, then cancel (which sets Status).
            await _sessions.UpdateOneAsync(s => s.Id == sessionId, updateDef);
            NotifyInstructorReassignedIfChanged(existing, updated);
            return await CancelSessionAsync(sessionId);
        }

        if (!string.IsNullOrWhiteSpace(updated.Status))
            updateDef = updateDef.Set(s => s.Status, updated.Status);

        var result = await _sessions.UpdateOneAsync(s => s.Id == sessionId, updateDef);

        // SPM-87 — notify the newly-assigned instructor (push + email-fallback)
        // only when the instructor actually changed, so no-op saves stay quiet.
        NotifyInstructorReassignedIfChanged(existing, updated);

        return result.ModifiedCount > 0;
    }

    /// <summary>
    /// SPM-87 — when a session's instructor is re-assigned, push + email the
    /// newly-assigned instructor. Fire-and-forget so a Mongo/staff lookup
    /// hiccup can't fail the primary save. Owner decision: notify only the
    /// NEW instructor; the previously-assigned instructor is not notified.
    /// No-op when the instructor didn't actually change (avoids firing on
    /// plain edits / no-op saves) or when there's no new instructor to notify.
    /// </summary>
    private void NotifyInstructorReassignedIfChanged(CalendarSession? existing, CalendarSession updated)
    {
        var oldInstructorId = existing?.InstructorId;
        var newInstructorId = updated.InstructorId;

        // Only fire on a genuine change to a non-empty new instructor.
        if (string.IsNullOrWhiteSpace(newInstructorId)) return;
        if (string.Equals(oldInstructorId, newInstructorId, StringComparison.Ordinal)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                var instructor = await _staff.Find(s => s.Id == newInstructorId).FirstOrDefaultAsync();
                if (instructor is null || string.IsNullOrWhiteSpace(instructor.UserId)) return;

                // Prefer the saved class metadata; fall back to the existing doc
                // for fields the override payload may not carry.
                var className = !string.IsNullOrWhiteSpace(updated.ClassName)
                    ? updated.ClassName
                    : (existing?.ClassName ?? "A class");
                var startTime = updated.StartTime != default
                    ? updated.StartTime
                    : (existing?.StartTime ?? updated.StartTime);
                var sessionId = existing?.Id ?? updated.Id;

                var payload = new PushPayload
                {
                    Title = "Class reassigned to you",
                    Body  = $"{className} · {StudioTime.Local(startTime):ddd HH:mm} was reassigned to you",
                    Icon  = "/icons/icon-192.png",
                    Badge = "/icons/icon-192.png",
                    Url   = $"/admin/calendar?session={sessionId}",
                    Tag   = $"reassigned-{sessionId}",
                };
                await _notifications.PublishAsync(instructor.UserId, NotificationCategory.ClassReassigned, payload);
            }
            catch
            {
                // Swallow — the publisher already logs internal failures;
                // this outer catch is for the lookup chain itself.
            }
        });
    }

    public async Task<IEnumerable<CalendarSession>> GetSessionsByDateAsync(DateTime date)
    {
        // Convert studio-local date to UTC window (start of day → end of day)
        var localStart = date.Date;
        var localEnd = localStart.AddDays(1);
        var utcStart = TimeZoneInfo.ConvertTimeToUtc(localStart, StudioTz);
        var utcEnd = TimeZoneInfo.ConvertTimeToUtc(localEnd, StudioTz);

        var filter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Gte(s => s.StartTime, utcStart),
            Builders<CalendarSession>.Filter.Lt(s => s.StartTime, utcEnd)
        );

        return await _sessions.Find(filter).SortBy(s => s.StartTime).ToListAsync();
    }

    // ── V2: Freelance Flow ────────────────────────────────────────────────

    public async Task<CalendarSession> CreateFreelanceSessionAsync(CalendarSession session)
    {
        session.Origin = "FREELANCE";
        session.IsFreelance = true;
        session.CreatedAt = DateTime.UtcNow;
        await PopulateFreelanceSessionMetadataAsync(session);
        // SPM-70 — reject a freelance booking that would overlap an existing block.
        await EnsureNoBlockConflictForClassAsync(session);
        await _sessions.InsertOneAsync(session);
        return session;
    }

    public async Task<StudioRentalFinalizeResultDto?> CompleteFreelanceSessionAsync(string sessionId, int headcount)
    {
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null || !session.IsFreelance) return null;

        headcount = Math.Max(1, headcount);

        // Calculate credits to debit: group = headcount, private = 1
        var effectiveFormat = ResolveFreelanceFormat(session);
        var creditsToDebit = effectiveFormat == "PRIVATE"
            ? (headcount > 0 ? 1 : 0)
            : Math.Max(0, headcount);

        var effectiveStaffId = string.IsNullOrWhiteSpace(session.FreelanceStaffId)
            ? session.InstructorId
            : session.FreelanceStaffId;

        var explicitFixedFee = string.Equals(session.FreelanceBillingMode, "FIXED_FEE", StringComparison.OrdinalIgnoreCase);
        var effectivePackageId = explicitFixedFee
            ? null
            : await ResolveFreelancePackageIdAsync(
                session.FreelancePackageId,
                effectiveStaffId,
                effectiveFormat,
                creditsToDebit);
        var effectiveBillingMode = !string.IsNullOrWhiteSpace(effectivePackageId) ? "CREDITS" : "FIXED_FEE";

        if (string.Equals(session.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(session.FreelancePackageId)
            && effectiveBillingMode == "CREDITS")
        {
            return new StudioRentalFinalizeResultDto
            {
                Headcount = session.FreelanceHeadcount ?? headcount,
                BillingMode = "CREDITS",
                UsedCredits = true,
                RequiresCheckout = false,
                Message = "Freelance session was already completed.",
            };
        }

        // Debit credits before closing the session so a failed wallet operation
        // does not leave the class marked completed with no matching deduction.
        if (!string.IsNullOrWhiteSpace(effectivePackageId) && creditsToDebit > 0)
        {
            var adjusted = await _walletService.AdjustCreditAsync(
                effectivePackageId,
                -creditsToDebit,
                $"Freelance session #{sessionId} completed: {headcount} attendees, {creditsToDebit} credit(s) debited"
            );
            if (!adjusted)
            {
                throw new BusinessRuleException(
                    "FREELANCE.CREDIT_DEDUCTION_FAILED",
                    "The selected rental package does not have enough remaining credits.");
            }
        }

        StudioRentalFinalizeResultDto? checkoutResult = null;
        if (string.IsNullOrWhiteSpace(effectivePackageId))
        {
            checkoutResult = await CreateOrUpdateFreelanceSingleInvoiceAsync(
                session,
                effectiveStaffId,
                effectiveFormat,
                headcount);
        }

        // Update session status and headcount only after billing succeeds.
        var updateDef = Builders<CalendarSession>.Update
            .Set(s => s.Status, "COMPLETED")
            .Set(s => s.FreelanceStaffId, effectiveStaffId)
            .Set(s => s.FreelancePackageId, effectivePackageId)
            .Set(s => s.FreelanceFormat, effectiveFormat)
            .Set(s => s.FreelanceBillingMode, effectiveBillingMode)
            .Set(s => s.FreelanceInvoiceId, checkoutResult?.InvoiceId)
            .Set(s => s.FreelanceChargeAmount, checkoutResult?.ChargeAmount)
            .Set(s => s.FreelanceHeadcount, headcount)
            .Set(s => s.CurrentBookings, Math.Max(0, headcount))
            .Set(s => s.UpdatedAt, DateTime.UtcNow);
        await _sessions.UpdateOneAsync(s => s.Id == sessionId, updateDef);

        return checkoutResult ?? new StudioRentalFinalizeResultDto
        {
            Headcount = headcount,
            BillingMode = "CREDITS",
            UsedCredits = true,
            RequiresCheckout = false,
            Message = "Freelance session completed and rental credits were deducted.",
        };
    }

    private async Task PopulateFreelanceSessionMetadataAsync(CalendarSession session)
    {
        if (!session.IsFreelance) return;

        if (string.IsNullOrWhiteSpace(session.FreelanceStaffId))
            session.FreelanceStaffId = session.InstructorId;

        if (string.IsNullOrWhiteSpace(session.FreelanceFormat))
            session.FreelanceFormat = ResolveFreelanceFormat(session);

        if (string.IsNullOrWhiteSpace(session.FreelanceBillingMode))
            session.FreelanceBillingMode = string.IsNullOrWhiteSpace(session.FreelancePackageId) ? null : "CREDITS";

        // If this session was created outside the dedicated Studio Rentals flow,
        // carry the oldest active matching package so completion can still debit
        // the instructor's studio-rental wallet correctly.
        if (!string.Equals(session.FreelanceBillingMode, "FIXED_FEE", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(session.FreelancePackageId))
        {
            session.FreelancePackageId = await ResolveFreelancePackageIdAsync(
                null,
                session.FreelanceStaffId,
                session.FreelanceFormat,
                0);
        }
    }

    private string ResolveFreelanceFormat(CalendarSession session)
    {
        return string.Equals(session.FreelanceFormat, "PRIVATE", StringComparison.OrdinalIgnoreCase)
            ? "PRIVATE"
            : string.Equals(session.Format, "PRIVATE", StringComparison.OrdinalIgnoreCase)
                ? "PRIVATE"
                : "GROUP";
    }

    private async Task<string?> ResolveFreelancePackageIdAsync(
        string? packageId,
        string? staffId,
        string format,
        int creditsNeeded)
    {
        if (!string.IsNullOrWhiteSpace(packageId))
            return packageId;

        if (string.IsNullOrWhiteSpace(staffId))
            return null;

        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        if (staff == null || !string.Equals(staff.Role, "FREELANCE", StringComparison.OrdinalIgnoreCase))
            return null;
        if (string.IsNullOrWhiteSpace(staff.StudioRentalClientId))
            return null;

        var noExpiry = Builders<ClientPackage>.Filter.Eq(p => p.ExpiryDate, (DateTime?)null);
        var notExpired = Builders<ClientPackage>.Filter.Gt(p => p.ExpiryDate, DateTime.UtcNow);
        var filter = Builders<ClientPackage>.Filter.And(
            Builders<ClientPackage>.Filter.Eq(p => p.ClientId, staff.StudioRentalClientId),
            Builders<ClientPackage>.Filter.Eq(p => p.Format, format),
            Builders<ClientPackage>.Filter.In(p => p.Status, new[] { "ACTIVE", "LOW_BALANCE" }),
            Builders<ClientPackage>.Filter.Gt(p => p.CreditsRemaining, 0),
            Builders<ClientPackage>.Filter.Or(noExpiry, notExpired)
        );

        var packages = await _clientPackages.Find(filter)
            .SortBy(p => p.ExpiryDate)
            .ThenBy(p => p.ActivationDate)
            .ToListAsync();

        return packages
            .FirstOrDefault(p => creditsNeeded <= 0 || p.CreditsRemaining >= creditsNeeded)
            ?.Id;
    }

    private async Task<StudioRentalFinalizeResultDto> CreateOrUpdateFreelanceSingleInvoiceAsync(
        CalendarSession session,
        string? staffId,
        string format,
        int headcount)
    {
        if (string.IsNullOrWhiteSpace(staffId))
        {
            throw new BusinessRuleException(
                "FREELANCE.MISSING_INSTRUCTOR",
                "This studio rental class is missing its freelance instructor.");
        }

        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        if (staff == null || string.IsNullOrWhiteSpace(staff.StudioRentalClientId))
        {
            throw new BusinessRuleException(
                "FREELANCE.MISSING_LINKED_CLIENT",
                "This freelance instructor is missing their linked studio-rental client profile.");
        }

        var client = await _clients.Find(c => c.Id == staff.StudioRentalClientId).FirstOrDefaultAsync();
        if (client == null)
        {
            throw new BusinessRuleException(
                "FREELANCE.MISSING_CLIENT",
                "The linked studio-rental client profile could not be found.");
        }

        var product = await _products.Find(p =>
                p.IsActive
                && p.Type == "FREELANCE_SINGLE"
                && (p.FormatRestriction == format || p.FormatRestriction == "NONE" || p.FormatRestriction == "MIXED"))
            .SortByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync();

        if (product == null)
        {
            throw new BusinessRuleException(
                "FREELANCE.SINGLE_PRODUCT_REQUIRED",
                $"Create an active Studio Rental Single Class product for {format.ToLowerInvariant()} rentals before checking this class out.");
        }

        var chargeAmount = Math.Max(0, product.BasePrice) * Math.Max(1, headcount);
        if (chargeAmount <= 0)
        {
            throw new BusinessRuleException(
                "FREELANCE.ZERO_AMOUNT",
                "The studio rental single-class price must be greater than zero.");
        }

        var existingInvoice = await FindExistingFreelanceInvoiceAsync(session);
        if (existingInvoice != null && !string.Equals(existingInvoice.Status, "UNPAID", StringComparison.OrdinalIgnoreCase))
        {
            var amountPaid = await GetInvoicePaidAmountAsync(existingInvoice.Id!);
            return new StudioRentalFinalizeResultDto
            {
                Headcount = session.FreelanceHeadcount ?? headcount,
                BillingMode = "FIXED_FEE",
                UsedCredits = false,
                RequiresCheckout = Math.Max(0, existingInvoice.TotalNet - amountPaid) > 0,
                Message = "Freelance session was already finalized for checkout.",
                ClientId = client.Id,
                ClientName = client.FullName ?? staff.Name,
                InvoiceId = existingInvoice.Id,
                InvoiceNumber = existingInvoice.InvoiceNumber,
                InvoiceStatus = existingInvoice.Status,
                ChargeAmount = existingInvoice.TotalNet,
                BalanceDue = Math.Max(0, existingInvoice.TotalNet - amountPaid),
            };
        }

        var line = new InvoiceLine
        {
            ProductId = product.Id!,
            Quantity = headcount,
            UnitPrice = product.BasePrice,
            LineDiscount = 0m,
            LineTotal = chargeAmount,
            CalendarSessionId = session.Id,
            ProductTypeSnapshot = product.Type,
        };

        var notes = $"Studio rental single class | {session.ClassName} | {format} | {headcount} attendee(s)";

        Invoice invoice;
        if (existingInvoice == null)
        {
            invoice = await _invoiceService.CreateInvoiceAsync(new Invoice
            {
                ClientId = client.Id!,
                IssueDate = DateTime.UtcNow,
                Notes = notes,
                Lines = new List<InvoiceLine> { line },
            });
        }
        else
        {
            existingInvoice.ClientId = client.Id!;
            existingInvoice.IssueDate = DateTime.UtcNow;
            existingInvoice.Notes = notes;
            existingInvoice.PaymentMethod = null;
            existingInvoice.Lines = new List<InvoiceLine> { line };
            existingInvoice.TotalGross = chargeAmount;
            existingInvoice.TotalDiscount = 0m;
            existingInvoice.TotalTax = 0m;
            existingInvoice.TotalNet = chargeAmount;
            existingInvoice.Status = "UNPAID";
            existingInvoice.UpdatedAt = DateTime.UtcNow;
            await _invoices.ReplaceOneAsync(i => i.Id == existingInvoice.Id, existingInvoice);
            invoice = existingInvoice;
        }

        return new StudioRentalFinalizeResultDto
        {
            Headcount = headcount,
            BillingMode = "FIXED_FEE",
            UsedCredits = false,
            RequiresCheckout = true,
            Message = $"Freelance session finalized. Collect {chargeAmount:N0} at checkout.",
            ClientId = client.Id,
            ClientName = client.FullName ?? staff.Name,
            InvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            InvoiceStatus = invoice.Status,
            ChargeAmount = chargeAmount,
            BalanceDue = chargeAmount,
        };
    }

    private async Task<Invoice?> FindExistingFreelanceInvoiceAsync(CalendarSession session)
    {
        if (!string.IsNullOrWhiteSpace(session.FreelanceInvoiceId))
        {
            var linked = await _invoices.Find(i => i.Id == session.FreelanceInvoiceId).FirstOrDefaultAsync();
            if (linked != null) return linked;
        }

        if (string.IsNullOrWhiteSpace(session.Id))
            return null;

        var filter = Builders<Invoice>.Filter.ElemMatch(
            i => i.Lines,
            l => l.CalendarSessionId == session.Id);

        return await _invoices.Find(filter)
            .SortByDescending(i => i.IssueDate)
            .FirstOrDefaultAsync();
    }

    private async Task<decimal> GetInvoicePaidAmountAsync(string invoiceId)
    {
        var payments = await _payments.Find(p => p.InvoiceId == invoiceId).ToListAsync();
        return payments.Sum(p => p.AmountPaid);
    }
}
