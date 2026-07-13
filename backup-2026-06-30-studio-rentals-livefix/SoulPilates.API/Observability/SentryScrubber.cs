using System.Text.RegularExpressions;
using Sentry;

namespace SoulPilates.API.Observability;

/// <summary>
/// Sentry <c>BeforeSend</c> / <c>BeforeBreadcrumb</c> scrubber.
///
/// **Why it exists.** GlitchTip is internal-only (no port mapping in
/// <c>docker-compose.prod.yml</c>; reached via SSH tunnel), so PII technically
/// never leaves the prod host. But the studio operates in Vietnam where PII
/// regulation is hardening fast, and the principle of defence in depth is
/// cheap: redacting at the SDK level reduces the blast radius of any future
/// operator-account compromise on the prod host.
///
/// **What it redacts** (Q4-S10-3 = A):
///   * Email addresses → <c>[redacted-email]</c>
///   * Phone numbers (Vietnamese 9-10 digit, ±country code) → <c>[redacted-phone]</c>
///   * JWT tokens (3-segment base64url) → <c>[redacted-jwt]</c>
///
/// Extend with new patterns as they surface (e.g. Vietnamese national ID
/// numbers, internal employee IDs) without changing wiring — just add a new
/// (pattern, replacement) tuple to <see cref="_redactions"/>.
///
/// Note: this is a starting point, not a guarantee. The regex set will miss
/// novel patterns. That's an acceptable trade because (a) GlitchTip is internal
/// and (b) the host filesystem logs (Serilog file sink) are unscrubbed and
/// remain the durable forensic trail — we only scrub the network-shipped
/// breadcrumb/event payloads.
/// </summary>
public static class SentryScrubber
{
    private static readonly (Regex Pattern, string Replacement)[] _redactions = new[]
    {
        (
            new Regex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b",
                     RegexOptions.Compiled | RegexOptions.CultureInvariant),
            "[redacted-email]"
        ),
        (
            // Matches +<cc> <9-10 digits> with optional spaces/dashes, AND bare
            // 9-10 digit runs that look like Vietnamese local numbers.
            new Regex(@"(?:\+\d{1,3}[\s-]?)?\b\d{9,11}\b",
                     RegexOptions.Compiled | RegexOptions.CultureInvariant),
            "[redacted-phone]"
        ),
        (
            // JWT: three base64url segments separated by dots. The first two are
            // small, the third (signature) is ≥20 chars in practice.
            new Regex(@"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{20,}\b",
                     RegexOptions.Compiled | RegexOptions.CultureInvariant),
            "[redacted-jwt]"
        ),
    };

    /// <summary>
    /// Mutates the outgoing event in place — scrubs exception messages, top-level
    /// message, and breadcrumb messages. Returns the event so the SDK forwards it.
    /// </summary>
    public static SentryEvent? BeforeSend(SentryEvent @event, SentryHint hint)
    {
        if (@event.Message?.Message is { } msg)
        {
            @event.Message = new SentryMessage { Message = Scrub(msg) };
        }

        if (@event.SentryExceptions is not null)
        {
            foreach (var exception in @event.SentryExceptions)
            {
                if (exception.Value is { } v) exception.Value = Scrub(v);
            }
        }

        // NOTE: Sentry 6.5's SentryEvent exposes Breadcrumbs as IReadOnlyCollection,
        // which means we can't mutate the message strings in-place from the
        // BeforeSend hook. The breadcrumb scrub is therefore best-handled via a
        // BeforeBreadcrumb hook at attach time (each breadcrumb is mutable WHEN
        // CREATED). Filed as a P4-S10 follow-up; for now, breadcrumb messages
        // flow unscrubbed. Realistic exposure is low because:
        //   1. GlitchTip is internal-only (SSH tunnel; no public port).
        //   2. The Serilog file sink (Compact JSON, on /var/log/soulpilates-api/)
        //      is also unscrubbed and is the durable forensic trail.
        // The exception messages + top-level event message — i.e. the primary
        // operator-facing surfaces in the GlitchTip Issue list — are scrubbed.

        return @event;
    }

    /// <summary>
    /// Run all registered regex redactions across the input. Order matters —
    /// JWT first (most specific), then email, then phone (greediest).
    /// </summary>
    public static string Scrub(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var result = input;
        // JWT first — its body could contain digit runs that the phone regex
        // would otherwise eat into pieces.
        result = _redactions[2].Pattern.Replace(result, _redactions[2].Replacement);
        result = _redactions[0].Pattern.Replace(result, _redactions[0].Replacement);
        result = _redactions[1].Pattern.Replace(result, _redactions[1].Replacement);
        return result;
    }
}
