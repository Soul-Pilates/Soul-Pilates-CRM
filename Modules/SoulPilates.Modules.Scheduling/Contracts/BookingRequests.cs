namespace SoulPilates.Modules.Scheduling.Contracts;

public class JoinWaitlistRequest
{
    public string SessionId { get; set; } = null!;
    public string? PackageId { get; set; }
    public string? Goals { get; set; }
    public string? EquipmentType { get; set; }
}

public class IdentifyRequest
{
    public string? Phone { get; set; }
    public string? Email { get; set; }
}

public class ReserveRequest
{
    public string SessionId { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string Phone { get; set; } = null!;
    public string? Email { get; set; }
    public string? PackageId { get; set; }

    // Customer Booking Portal — Private class fields
    public string? Goals { get; set; }
    public string? EquipmentType { get; set; }

    /// <summary>
    /// Number of seats this customer wants to book (Issue #3). Defaults to 1.
    /// Server-clamped to 1 for PRIVATE sessions; capped at remaining capacity.
    /// </summary>
    public int Quantity { get; set; } = 1;

    /// <summary>Marketing attribution — where this booking came from (instagram, facebook, tiktok, google, referral, …).</summary>
    public string? MarketingSource { get; set; }

    /// <summary>Optional extra attribution detail (UTM medium/campaign or referrer host).</summary>
    public string? MarketingDetail { get; set; }

    /// <summary>Claimed booking-page offer, if any — its promo code + type (BRING_A_FRIEND / BOGO / FREE_SOCKS / DISCOUNT).</summary>
    public string? PromoCode { get; set; }
    public string? OfferType { get; set; }
}

public class ReleaseReservationRequest
{
    public string AttendanceId { get; set; } = null!;
    /// <summary>
    /// Optional ownership guard — when provided, the attendance's <c>ClientId</c>
    /// must match. Prevents one customer from releasing another's reservation.
    /// </summary>
    public string? ClientId { get; set; }
}
