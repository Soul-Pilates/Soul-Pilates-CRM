using System.Text;
using FluentAssertions;
using SoulPilates.Services.Email;

namespace SoulPilates.Tests.Services.Email;

/// <summary>
/// P3-S07 — RFC 5545 emitter tests. Pure-function, no fixture needed.
///
/// We're not validating the entire RFC; we're locking in the four
/// invariants that real-world calendar clients are picky about:
/// (1) the VCALENDAR/VEVENT skeleton, (2) UTC date format,
/// (3) special-character escaping per §3.3.11, (4) cancellations
/// using METHOD:CANCEL + STATUS:CANCELLED.
/// </summary>
public class IcsCalendarBuilderTests
{
    private static readonly DateTime SampleStart =
        new(2026, 4, 20, 10, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime SampleEnd =
        new(2026, 4, 20, 11, 0, 0, DateTimeKind.Utc);

    private static string Decode(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    [Fact]
    public void Emits_minimal_valid_vcalendar()
    {
        // Calendar clients are picky about ordering: VCALENDAR open
        // first, VEVENT inside, both closed in the right order.
        var ics = Decode(IcsCalendarBuilder.BuildEventInvite(
            uid: "BR-12345@soulpilates.com.vn",
            startUtc: SampleStart,
            endUtc: SampleEnd,
            summary: "Pilates Mat — Anna",
            description: "Reformer studio class",
            location: "Soul Pilates Da Nang"));

        ics.Should().StartWith("BEGIN:VCALENDAR\r\n");
        ics.Should().EndWith("END:VCALENDAR\r\n");
        ics.Should().Contain("BEGIN:VEVENT\r\n");
        ics.Should().Contain("END:VEVENT\r\n");
        ics.Should().Contain("METHOD:REQUEST\r\n");
        ics.Should().Contain("UID:BR-12345@soulpilates.com.vn\r\n");
        // VEVENT must be inside VCALENDAR — guard against accidental
        // closing-tag swap during a future refactor.
        ics.IndexOf("BEGIN:VEVENT").Should().BeGreaterThan(ics.IndexOf("BEGIN:VCALENDAR"));
        ics.IndexOf("END:VEVENT").Should().BeLessThan(ics.IndexOf("END:VCALENDAR"));
    }

    [Fact]
    public void Encodes_utc_dates_as_basic_format()
    {
        // RFC 5545 §3.3.5 form 2: yyyyMMdd'T'HHmmss'Z' with no
        // separators. Apple Calendar specifically requires this exact
        // shape — extended ISO 8601 (with hyphens/colons) won't import.
        var ics = Decode(IcsCalendarBuilder.BuildEventInvite(
            uid: "X@y.com",
            startUtc: SampleStart,
            endUtc: SampleEnd,
            summary: "x"));

        ics.Should().Contain("DTSTART:20260420T100000Z\r\n");
        ics.Should().Contain("DTEND:20260420T110000Z\r\n");
    }

    [Fact]
    public void Escapes_summary_special_characters()
    {
        // §3.3.11: backslash, semicolon, comma, and newline must each
        // be backslash-escaped or calendar imports break / silently
        // truncate. Backslash MUST escape first so subsequent escapes
        // don't double-encode their own backslash sequences.
        var ics = Decode(IcsCalendarBuilder.BuildEventInvite(
            uid: "X@y.com",
            startUtc: SampleStart,
            endUtc: SampleEnd,
            summary: "Title; with, special\nchars\\"));

        // Backslash escaped as \\
        ics.Should().Contain(@"\\");
        // Semicolon escaped as \;
        ics.Should().Contain(@"\;");
        // Comma escaped as \,
        ics.Should().Contain(@"\,");
        // Literal newline replaced by literal "\n" (two chars).
        ics.Should().Contain(@"\n");
        // The raw newline character must NOT survive into the SUMMARY
        // line — that would create an unexpected line-break in the ICS
        // and confuse parsers.
        var summaryLine = ics.Split("\r\n")
            .Single(line => line.StartsWith("SUMMARY:"));
        summaryLine.Should().NotContain("\n");
    }

    [Fact]
    public void Cancellation_uses_method_cancel_and_status_cancelled()
    {
        // RFC 5546 §3.2.5: a cancellation re-uses the original UID so
        // calendar clients can find and remove the event. METHOD:CANCEL
        // tells the client this is a cancellation, STATUS:CANCELLED
        // makes it explicit, and SEQUENCE:1 (vs 0 for the original
        // invite) guarantees the cancellation is preferred.
        var ics = Decode(IcsCalendarBuilder.BuildEventCancellation(
            uid: "BR-12345@soulpilates.com",
            startUtc: SampleStart,
            endUtc: SampleEnd,
            summary: "Pilates Mat — Anna"));

        ics.Should().Contain("METHOD:CANCEL\r\n");
        ics.Should().Contain("STATUS:CANCELLED\r\n");
        ics.Should().Contain("SEQUENCE:1\r\n");
        // Same UID as the original invite — this is the linchpin.
        ics.Should().Contain("UID:BR-12345@soulpilates.com\r\n");
    }
}
