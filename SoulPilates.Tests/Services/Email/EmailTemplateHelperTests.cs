using FluentAssertions;
using SoulPilates.Services.Email;

namespace SoulPilates.Tests.Services.Email;

/// <summary>
/// P3-S07 — Shared-chrome layout helper tests. Pure-function, no
/// fixture needed.
///
/// The three guards here lock in the chrome contract before P3-S08
/// adds a fifth template that consumes it: the wrapper produces a
/// full HTML doc, user-supplied data is HTML-encoded by the helper
/// caller, and the address footer always renders (operator regression
/// would lose Soul Pilates branding in the field).
/// </summary>
public class EmailTemplateHelperTests
{
    [Fact]
    public void Layout_emits_full_html_document_with_inner_content()
    {
        var html = EmailTemplateHelper.Layout(
            heading: "Booking Confirmed",
            subtitleVi: "Đặt lịch thành công",
            innerHtml: "<p>Hi <strong>Anna</strong>,</p>");

        // Full doc — most mail clients ignore content outside the
        // <html> root, but a missing DOCTYPE breaks Outlook desktop's
        // "save as HTML" export. Lock it in.
        html.Should().Contain("<!DOCTYPE html>");
        html.Should().Contain("</html>");

        // Branding header is the visual anchor of every email.
        html.Should().Contain("Soul Pilates");
        html.Should().Contain("DA NANG STUDIO");

        // Caller-supplied content placed verbatim. NOTE: no escaping
        // — the helper trusts the caller. The companion EncodeText
        // method is what callers use for user data.
        html.Should().Contain("Booking Confirmed");
        html.Should().Contain("Đặt lịch thành công");
        html.Should().Contain("<p>Hi <strong>Anna</strong>,</p>");
    }

    [Fact]
    public void EncodeText_escapes_html_entities()
    {
        // Without escaping a client name like "<script>alert(1)</script>"
        // (vanishingly unlikely, but hostile) or even "O'Connor & Co"
        // (extremely likely) breaks the rendered email. Wraps
        // WebUtility.HtmlEncode with a null-safe guard.
        EmailTemplateHelper.EncodeText("<script>alert(1)</script>")
            .Should().Be("&lt;script&gt;alert(1)&lt;/script&gt;");
        EmailTemplateHelper.EncodeText("O'Connor & Co")
            .Should().Be("O&#39;Connor &amp; Co");

        // Null-safety: the receipt-template invocations occasionally
        // pass null for missing fields. Helper must not throw.
        EmailTemplateHelper.EncodeText(null).Should().BeEmpty();
        EmailTemplateHelper.EncodeText(string.Empty).Should().BeEmpty();
    }

    [Fact]
    public void Layout_always_renders_address_footer()
    {
        // Regression guard. The address footer is the only place the
        // studio's location appears in the email body — a future
        // "clean up the helper" PR could easily delete it without
        // realising. This test fails loudly if anyone tries.
        var html = EmailTemplateHelper.Layout(
            heading: "Anything",
            subtitleVi: "x",
            innerHtml: "<p>body</p>");

        html.Should().Contain(EmailTemplateHelper.StudioLocation);
        html.Should().Contain("📍");
    }
}
