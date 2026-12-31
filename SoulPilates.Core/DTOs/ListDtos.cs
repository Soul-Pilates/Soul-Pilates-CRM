using System;
using System.Collections.Generic;

namespace SoulPilates.Core.DTOs;

/// <summary>
/// One additional person a multi-seat booking is being split onto. Each already
/// resolves to a real client (picked from search, or a quick walk-in created by
/// the caller before splitting).
/// </summary>
public class SplitSeatDto
{
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = "";
    public string? ClientPhone { get; set; }
}

/// <summary>
/// Read-only, instructor-safe client profile shown from the instructor PWA roster.
/// Deliberately excludes all financial data (payments, balances, invoices,
/// lifetime value) — contact, health and visit info only.
/// </summary>
public class InstructorClientProfileDto
{
    public string ClientId { get; set; } = null!;
    public string Name { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? MedicalHistory { get; set; }
    public DateTime? DateOfBirth { get; set; }
    public string? ReferralSource { get; set; }
    public List<string> Tags { get; set; } = new();
    public int TotalVisits { get; set; }
    public DateTime? LastVisit { get; set; }
    public DateTime? MemberSince { get; set; }
    /// <summary>True when contact / marketing fields were withheld because the caller is a plain Instructor.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool InfoRestricted { get; set; }
}

/// <summary>
/// Generic paginated result wrapper used by list endpoints
/// (invoices, bookings, etc.) to return both items and pagination metadata.
/// </summary>
public class PagedResult<T>
{
    public List<T> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages { get; set; }
}

// ━━ Invoice List DTOs ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

/// <summary>Query parameters for the paginated invoice list endpoint.</summary>
public class InvoiceListQuery
{
    public int Page { get; set; } = 1;
    public int Limit { get; set; } = 25;
    public string? Status { get; set; }
    public string? ClientId { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? Search { get; set; }
    public bool? HasBookingLink { get; set; }
    public string Sort { get; set; } = "issueDate";
    public string Order { get; set; } = "desc";
}

/// <summary>Lightweight row DTO for the admin invoices list table.</summary>
public class InvoiceListDto
{
    public string Id { get; set; } = null!;
    public string InvoiceNumber { get; set; } = null!;
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = "Walk-in";
    public DateTime IssueDate { get; set; }
    public string Status { get; set; } = "PENDING";
    public decimal Subtotal { get; set; }
    public decimal TotalDiscount { get; set; }
    public decimal TotalNet { get; set; }
    public decimal TotalPaid { get; set; }
    public decimal BalanceDue { get; set; }
    public string? PaymentMethod { get; set; }
    public string ItemsSummary { get; set; } = "";
    public int LineCount { get; set; }
    public string? Notes { get; set; }
    /// <summary>Online processing surcharge (Stripe fee) collected from the customer. 0 for non-Stripe invoices.</summary>
    public decimal OnlineFeeAmount { get; set; }
    // Booking link (from first InvoiceLine that has an AttendanceId)
    public string? LinkedAttendanceId { get; set; }
    public string? LinkedSessionId { get; set; }
}

/// <summary>Full invoice detail DTO including lines and payments.</summary>
public class InvoiceDetailDto
{
    public bool IsOnlineDeposit { get; set; }
    public string Id { get; set; } = null!;
    public string InvoiceNumber { get; set; } = null!;
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = "Walk-in";
    public DateTime IssueDate { get; set; }
    public string Status { get; set; } = "UNPAID";
    public decimal TotalGross { get; set; }
    public decimal TotalDiscount { get; set; }
    public decimal TotalTax { get; set; }
    public decimal TotalNet { get; set; }
    public decimal TotalPaid { get; set; }
    public decimal BalanceDue { get; set; }
    public string? Notes { get; set; }
    /// <summary>Top-level payment method stamped at settlement. "CREDIT" for package invoices.</summary>
    public string? PaymentMethod { get; set; }
    /// <summary>Online processing surcharge (Stripe fee) collected from the customer. 0 for non-Stripe invoices.</summary>
    public decimal OnlineFeeAmount { get; set; }
    public List<InvoiceLineDetailDto> Lines { get; set; } = new();
    public List<InvoicePaymentDto> Payments { get; set; } = new();
}

public class InvoiceLineDetailDto
{
    public string? ProductId { get; set; }
    public string ProductName { get; set; } = "Item";
    public string? VariantId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineDiscount { get; set; }
    public decimal LineTotal { get; set; }
    public string? AttendanceId { get; set; }
    public string? CalendarSessionId { get; set; }
    public string? ProductTypeSnapshot { get; set; }
}

public class InvoicePaymentDto
{
    public string? SePayCode { get; set; }
    public string? PaymentPurpose { get; set; }
    public string? BankReference { get; set; }
    public bool CanUndoCashBalance { get; set; }
    public bool IsReversed { get; set; }
    public string? ReversesPaymentId { get; set; }
    public string? ReversalReason { get; set; }
    public string Id { get; set; } = null!;
    public DateTime PaymentDate { get; set; }
    public decimal AmountPaid { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
}

// ━━ Booking List DTOs ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

/// <summary>Query parameters for the paginated booking list endpoint.</summary>
public class BookingListQuery
{
    public int Page { get; set; } = 1;
    public int Limit { get; set; } = 25;
    public string? Status { get; set; }
    public string? PaymentStatus { get; set; }
    public string? PaymentMethod { get; set; }
    public string? ClientId { get; set; }
    public string? SessionId { get; set; }
    public string? InstructorId { get; set; }
    public string? Format { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? Search { get; set; }
    public string Sort { get; set; } = "bookedAt";
    public string Order { get; set; } = "desc";
}

/// <summary>Lightweight row DTO for the admin bookings list table.</summary>
public class BookingListDto
{
    public string AttendanceId { get; set; } = null!;
    public string? CalendarSessionId { get; set; }
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = "Unknown";
    public string? ClientPhone { get; set; }
    public string? BookingReference { get; set; }
    public DateTime BookedAt { get; set; }
    public string Status { get; set; } = "BOOKED";
    public string? BookingSource { get; set; }
    /// <summary>Marketing attribution — where the customer came from (google_ads, google, instagram, facebook, tiktok, direct, …).</summary>
    public string? MarketingSource { get; set; }
    /// <summary>Booking-page offer/promo code attached to this booking (null = none).</summary>
    public string? PromoCode { get; set; }
    public bool IsBringAFriend { get; set; }
    // Session info (denormalised)
    public DateTime? SessionStartTime { get; set; }
    public string? ClassName { get; set; }
    public string? Format { get; set; }
    public string? InstructorName { get; set; }
    public string? InstructorId { get; set; }
    /// <summary>Seats this booking covers. A PRIVATE booking with Quantity == 2 is a
    /// Duo Class (SPM-98) — the admin bookings list badges it explicitly.</summary>
    public int Quantity { get; set; } = 1;
    // Payment info
    public string? PaymentMethod { get; set; }
    public decimal AmountPaid { get; set; }
    public decimal AmountDueAtStudio { get; set; }
    public bool IsFreeClass { get; set; }
    /// <summary>Computed: "paid", "partial", "unpaid", "free"</summary>
    public string PaymentStatus { get; set; } = "unpaid";
    // Invoice link (reverse lookup via InvoiceLine.AttendanceId)
    public string? LinkedInvoiceId { get; set; }
    public string? LinkedInvoiceNumber { get; set; }
}

// ━━ Class (Session) List DTOs ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

/// <summary>Query parameters for the paginated class/session list endpoint.</summary>
public class ClassListQuery
{
    public int Page { get; set; } = 1;
    public int Limit { get; set; } = 25;
    public string? Status { get; set; }
    public string? Format { get; set; }
    public string? InstructorId { get; set; }
    public string? Origin { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? Search { get; set; }
    public string Sort { get; set; } = "startTime";
    public string Order { get; set; } = "desc";
    /// <summary>When true, only returns sessions with at least one booking (CurrentBookings &gt;= 1).</summary>
    public bool? HasAttendees { get; set; }
}

/// <summary>Lightweight row DTO for the admin classes list table.</summary>
public class ClassListDto
{
    public string Id { get; set; } = null!;
    public string ClassName { get; set; } = "";
    public string Format { get; set; } = "GROUP";
    public string DifficultyLevel { get; set; } = "ALL_LEVELS";
    public string FocusArea { get; set; } = "FULL_BODY";
    public string InstructorId { get; set; } = "";
    public string InstructorName { get; set; } = "";
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public string Status { get; set; } = "SCHEDULED";
    public string Origin { get; set; } = "MATERIALISED";
    public int Capacity { get; set; }
    public int CurrentBookings { get; set; }
    public int SpotsLeft { get; set; }
    public bool IsOverride { get; set; }
    public decimal? DropInPrice { get; set; }
    /// <summary>SPM-91 — false = hidden from the public booking page. Defaults true.</summary>
    public bool IsPublic { get; set; } = true;
}

/// <summary>Full class detail DTO including attendee roster and commission snapshot.</summary>
public class ClassDetailDto
{
    public string Id { get; set; } = null!;
    public string ClassName { get; set; } = "";
    public string Format { get; set; } = "GROUP";
    public string DifficultyLevel { get; set; } = "ALL_LEVELS";
    public string FocusArea { get; set; } = "FULL_BODY";
    public string? EquipmentType { get; set; }
    public string InstructorId { get; set; } = "";
    public string InstructorName { get; set; } = "";
    public string? InstructorPhotoUrl { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public string Status { get; set; } = "SCHEDULED";
    public string Origin { get; set; } = "MATERIALISED";
    public bool IsOverride { get; set; }
    public string? OverrideNote { get; set; }
    /// <summary>SPM-91 — false = hidden from the public booking page. Defaults true.</summary>
    public bool IsPublic { get; set; } = true;
    public int Capacity { get; set; }
    public int CurrentBookings { get; set; }
    public int SpotsLeft { get; set; }
    public decimal? DropInPrice { get; set; }
    public bool IsFreelance { get; set; }
    public int? FreelanceHeadcount { get; set; }
    public string? ClassBlueprintId { get; set; }
    public List<string> Tags { get; set; } = new();
    public List<ClassAttendeeDto> Attendees { get; set; } = new();
    public ClassCommissionSnapshotDto? CommissionSnapshot { get; set; }
    /// <summary>SPM — per-class instructor commission override (VND); null = computed normally.</summary>
    public decimal? CommissionOverride { get; set; }
    /// <summary>True when attendee contact / package / spend fields were withheld because the caller is a plain Instructor.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClientInfoRestricted { get; set; }
}

/// <summary>
/// Lightweight roster row for the admin calendar — attendee chips plus the
/// invoice-reconciled "still owes money" flag that drives the neon
/// needs-checkout glow on a finished class.
/// </summary>
public class SessionRosterDto
{
    public string Id { get; set; } = null!;
    public string ClientId { get; set; } = "";
    public string? ClientName { get; set; }
    public string? ClientPhone { get; set; }
    public string Status { get; set; } = "BOOKED";
    public int Quantity { get; set; } = 1;
    public string BookingSource { get; set; } = "ONLINE";
    /// <summary>"paid" | "partial" | "unpaid" | "free" | "package"</summary>
    public string PaymentStatus { get; set; } = "unpaid";
    /// <summary>True when this active attendee still owes money (unpaid/partial), invoice-reconciled.</summary>
    public bool StillOwes { get; set; }
}

/// <summary>One attendee row in the class detail roster.</summary>
public class ClassAttendeeDto
{
    public string AttendanceId { get; set; } = null!;
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = "Unknown";
    public string? ClientPhone { get; set; }
    public string? ClientEmail { get; set; }
    public string? BookingReference { get; set; }
    public string Status { get; set; } = "BOOKED";
    public string BookingSource { get; set; } = "ONLINE";
    public DateTime BookedAt { get; set; }
    public string? PaymentMethod { get; set; }
    public decimal AmountPaid { get; set; }
    public decimal AmountDueAtStudio { get; set; }
    public bool IsFreeClass { get; set; }
    public bool CountsTowardsCommission { get; set; }
    /// <summary>Number of seats this attendance row represents. Defaults to 1.</summary>
    public int Quantity { get; set; } = 1;
    /// <summary>Computed: "paid", "partial", "unpaid", "free", "package"</summary>
    public string PaymentStatus { get; set; } = "unpaid";
    /// <summary>
    /// SPM-84 — true when this session is the client's first-ever non-cancelled
    /// attendance at the studio (NEW client); false = Recurring. Defaults false
    /// so legacy/unscored rows render as Recurring.
    /// </summary>
    public bool IsNew { get; set; } = false;
    /// <summary>
    /// True when the attendee's Client has no linked customer account — i.e. they
    /// booked as a guest (guest checkout or admin-created) and never finished
    /// creating an account. Drives the "GUEST" tag on the calendar roster.
    /// </summary>
    public bool IsGuest { get; set; } = false;
    /// <summary>Booking-page promo code attached to this booking (null = none). Drives the reception offer badge.</summary>
    public string? PromoCode { get; set; }
    /// <summary>True when this is a bring-a-friend booking (2 seats, one free).</summary>
    public bool IsBringAFriend { get; set; } = false;
    /// <summary>
    /// SPM-85 — true when this attendee still owes money for the session,
    /// using the same rule the POS uses: excludes PACKAGE_CREDIT and free
    /// classes; PAY_AT_STUDIO (or unset) with no amount paid is unpaid, and a
    /// PARTIAL payment with an outstanding balance is also unpaid. Defaults
    /// false so settled/legacy rows do not show a missing-payment tag.
    /// </summary>
    public bool IsUnpaid { get; set; } = false;
    // Cross-reference links
    public string? LinkedInvoiceId { get; set; }
    public string? LinkedInvoiceNumber { get; set; }
}

/// <summary>
/// Live commission estimate for the instructor on this specific class.
/// Computed at view time from the current Staff rate sheet (not from a
/// persisted payroll run). Labelled as an estimate so admins understand
/// the final number lives in the payroll/washout module.
/// </summary>
public class ClassCommissionSnapshotDto
{
    public string InstructorId { get; set; } = "";
    public string InstructorName { get; set; } = "";
    public string CommissionModel { get; set; } = "";
    /// <summary>Flat VND rate earned for teaching this class (group model).</summary>
    public decimal FlatRateEarned { get; set; }
    /// <summary>Per-head bonus earned (attendeeCount × GroupRatePerHead).</summary>
    public decimal PerHeadEarned { get; set; }
    /// <summary>Total estimated commission for this single class.</summary>
    public decimal TotalEstimated { get; set; }
    /// <summary>Number of attendees counted in the estimate (checked-in or booked).</summary>
    public int AttendeeCount { get; set; }
    /// <summary>True if this estimate is live; false means the class status prevented calculation.</summary>
    public bool IsEstimate { get; set; } = true;

    // ── PERCENTAGE_TIERED fields ──────────────────────────────────────
    /// <summary>Total class revenue from arrived attendees before commission is applied.</summary>
    public decimal ClassRevenue { get; set; }
    /// <summary>The commission percentage applied (already resolved from tiered ladder, e.g. 0.20 = 20%).</summary>
    public decimal CommissionRate { get; set; }
    /// <summary>Which class number this is in the month (for tier progress display).</summary>
    public int MonthClassCount { get; set; }
    /// <summary>The commission amount computed as ClassRevenue × CommissionRate.</summary>
    public decimal CommissionEarned { get; set; }
}
