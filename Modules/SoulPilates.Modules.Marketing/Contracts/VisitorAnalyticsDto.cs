using System.Collections.Generic;

namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>Payload accepted by the anonymous POST /api/track beacon.</summary>
public class TrackEventRequest
{
    public string Type { get; set; } = "pageview";   // "pageview" | "funnel_step" | "offer_shown" | "offer_claimed"
    public string VisitorId { get; set; } = null!;
    public string SessionId { get; set; } = null!;
    public string? Path { get; set; }
    public string? Referrer { get; set; }
    public string? FunnelStep { get; set; }           // enum name for funnel_step events
    public string? OfferKey { get; set; }             // offer slug for offer_shown / offer_claimed events
    public long? OccurredAtMs { get; set; }           // client epoch millis (optional)
}

/// <summary>One row of the booking-offer funnel: shown → claimed → booked.</summary>
public class OfferFunnelRow
{
    public string OfferKey { get; set; } = "";
    public string Label { get; set; } = "";
    public int Shown { get; set; }      // distinct visitors who saw the offer in the popup
    public int Claimed { get; set; }    // distinct visitors who clicked "claim"
    public int Booked { get; set; }     // completed bookings carrying this offer's promo code (non-cancelled)
    public double ClaimRate { get; set; }
    public double BookRate { get; set; }
}

/// <summary>Roll-up powering the Visitors tab headline stats + breakdowns.</summary>
public class VisitorSummaryDto
{
    public int TotalVisitors { get; set; }        // distinct VisitorId in range
    public int NewVisitors { get; set; }          // first-seen within range
    public int ReturningVisitors { get; set; }    // seen before AND in range
    public int TotalPageviews { get; set; }
    public List<VisitorBreakdownRow> Countries { get; set; } = new();
    public List<VisitorBreakdownRow> Referrers { get; set; } = new();
}

/// <summary>Generic labelled count + share for country/referrer bars.</summary>
public class VisitorBreakdownRow
{
    public string Label { get; set; } = "";
    public int Visitors { get; set; }
    public double Percentage { get; set; }
}

/// <summary>One row per booking-funnel stage with step-to-step drop-off.</summary>
public class FunnelStepRow
{
    public string Step { get; set; } = "";
    public int Order { get; set; }
    public int Sessions { get; set; }             // distinct SessionId that reached this step
    public double ConversionFromStart { get; set; } // % of ScheduleViewed that reached here
    public double DropoffFromPrevious { get; set; } // % lost vs the previous step
}
