using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

/// <summary>
/// Public, first-party gateway for the customer-facing TikTok Pixel. The browser
/// fires the Pixel AND posts the same event here (same eventId); we forward it to
/// TikTok's Events API server-side with the request IP + user-agent and hashed
/// customer data. Because this endpoint is on our own domain it isn't blocked by
/// the ad-blockers / iOS restrictions that drop TikTok's browser pixel, so
/// conversions the Pixel loses are still counted — de-duplicated by eventId.
/// Same design as <see cref="MetaTrackingController"/>.
/// </summary>
[ApiController]
[Route("api/tiktok")]
[AllowAnonymous]
public class TiktokTrackingController : ControllerBase
{
    private readonly ITiktokEventsService _tiktok;

    public TiktokTrackingController(ITiktokEventsService tiktok) => _tiktok = tiktok;

    /// <summary>Public Pixel config for the browser loader. Never exposes the Events API token.</summary>
    [HttpGet("config")]
    public IActionResult Config() =>
        Ok(new { pixelCode = _tiktok.PixelCode, enabled = _tiktok.BrowserEnabled });

    public class TiktokEventRequest
    {
        public string EventName { get; set; } = "";
        public string EventId { get; set; } = "";
        public string? EventSourceUrl { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? ExternalId { get; set; }
        public string? Ttp { get; set; }
        public string? Ttclid { get; set; }
        public decimal? Value { get; set; }
        public string? Currency { get; set; }
        public string? ContentName { get; set; }
        public string? ContentCategory { get; set; }
        public List<string>? ContentIds { get; set; }
    }

    [HttpPost("event")]
    public async Task<IActionResult> Event([FromBody] TiktokEventRequest req, CancellationToken ct)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.EventName) || string.IsNullOrWhiteSpace(req.EventId))
            return Ok(new { ok = false }); // silently ignore malformed pings

        await _tiktok.SendEventAsync(new TiktokConversionEvent
        {
            EventName = req.EventName,
            EventId = req.EventId,
            EventSourceUrl = req.EventSourceUrl,
            Email = req.Email,
            Phone = req.Phone,
            ExternalId = req.ExternalId,
            Ttp = req.Ttp,
            Ttclid = req.Ttclid,
            Value = req.Value,
            Currency = req.Currency,
            ContentName = req.ContentName,
            ContentCategory = req.ContentCategory,
            ContentIds = req.ContentIds,
            ClientIpAddress = ResolveClientIp(),
            ClientUserAgent = Request.Headers.UserAgent.ToString(),
        }, ct);

        return Ok(new { ok = true });
    }

    /// <summary>Real client IP is the first X-Forwarded-For hop behind nginx.</summary>
    private string? ResolveClientIp()
    {
        var xff = Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(xff))
            return xff.Split(',')[0].Trim();
        return HttpContext.Connection.RemoteIpAddress?.ToString();
    }
}
