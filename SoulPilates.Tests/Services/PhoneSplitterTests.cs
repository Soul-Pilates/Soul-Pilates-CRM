using FluentAssertions;
using SoulPilates.Services;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P2-S13 — pure-function tests for <see cref="PhoneSplitter.Split(string?)"/>.
/// No Mongo required: the heuristic is purely a string operation.
///
/// <para>
/// Coverage targets all the cases the migration's side-report calls out:
/// <list type="bullet">
///   <item>Vietnamese mobiles in concat-form (the most common in the studio's
///         sheet, e.g. <c>"+84901234567"</c>).</item>
///   <item>Vietnamese mobiles missing the "+CC" prefix (default to +84).</item>
///   <item>NANP (US/Canada) numbers — single-digit dial code "+1".</item>
///   <item>Three-digit country codes that overlap with shorter ones
///         (e.g. <c>"+852"</c> Hong Kong vs <c>"+85"</c> unassigned).</item>
///   <item>Loosely formatted inputs (spaces, dashes, parentheses).</item>
///   <item>Edge cases: null, empty, whitespace-only, "+", non-digits.</item>
/// </list>
/// </para>
/// </summary>
public class PhoneSplitterTests
{
    [Theory]
    // Vietnamese mobile, full E.164 form
    [InlineData("+84901234567", "+84", "901234567")]
    // Same with spaces/dashes — must be tolerated
    [InlineData("+84 901 234 567", "+84", "901234567")]
    [InlineData("+84-901-234-567", "+84", "901234567")]
    // Vietnamese mobile, locally formatted (no +CC) — default to +84, drop leading 0
    [InlineData("0901234567", "+84", "901234567")]
    [InlineData("0901-234-567", "+84", "901234567")]
    // NANP — single-digit code
    [InlineData("+14155552671", "+1", "4155552671")]
    [InlineData("+1 (415) 555-2671", "+1", "4155552671")]
    // 3-digit code that musn't be greedily consumed as "+8"
    [InlineData("+85291234567", "+852", "91234567")]
    // 2-digit codes
    [InlineData("+447911123456", "+44", "7911123456")]
    [InlineData("+33612345678", "+33", "612345678")]
    [InlineData("+6591234567", "+65", "91234567")]
    // 3-digit Cambodia
    [InlineData("+85512345678", "+855", "12345678")]
    public void Split_returns_expected_pair(string input, string expectedCc, string expectedNational)
    {
        var (cc, national) = PhoneSplitter.Split(input);
        cc.Should().Be(expectedCc);
        national.Should().Be(expectedNational);
    }

    [Fact]
    public void Split_null_returns_null_pair()
    {
        var (cc, national) = PhoneSplitter.Split(null);
        cc.Should().BeNull();
        national.Should().BeNull();
    }

    [Fact]
    public void Split_empty_returns_null_pair()
    {
        var (cc, national) = PhoneSplitter.Split("");
        cc.Should().BeNull();
        national.Should().BeNull();
    }

    [Fact]
    public void Split_whitespace_only_returns_null_pair()
    {
        var (cc, national) = PhoneSplitter.Split("   ");
        cc.Should().BeNull();
        national.Should().BeNull();
    }

    [Fact]
    public void Split_just_plus_sign_returns_null()
    {
        // No digits after the +; nothing meaningful to split.
        var (cc, national) = PhoneSplitter.Split("+");
        cc.Should().BeNull();
        national.Should().BeNull();
    }

    [Fact]
    public void Split_unknown_country_code_takes_best_effort_two_digits()
    {
        // Madagascar (+261) is intentionally NOT in the known-codes list —
        // the splitter falls back to "best effort": peel off 2 digits and
        // proceed. The migration command surfaces this as a warning so the
        // owner can spot-check.
        var (cc, national) = PhoneSplitter.Split("+261201234567");
        cc.Should().Be("+26");           // best-effort 2-digit guess
        national.Should().Be("1201234567"); // remainder
    }

    [Fact]
    public void Split_local_form_strips_all_non_digits()
    {
        var (cc, national) = PhoneSplitter.Split("(0901) 234-567");
        cc.Should().Be("+84");
        national.Should().Be("901234567");
    }

    [Fact]
    public void LooksConcatenated_returns_true_for_plus_prefix()
    {
        PhoneSplitter.LooksConcatenated("+84901234567").Should().BeTrue();
        PhoneSplitter.LooksConcatenated("+1 4155552671").Should().BeTrue();
    }

    [Fact]
    public void LooksConcatenated_returns_false_for_local_form()
    {
        PhoneSplitter.LooksConcatenated("0901234567").Should().BeFalse();
        PhoneSplitter.LooksConcatenated("901234567").Should().BeFalse();
    }

    [Fact]
    public void LooksConcatenated_returns_false_for_null_or_empty()
    {
        PhoneSplitter.LooksConcatenated(null).Should().BeFalse();
        PhoneSplitter.LooksConcatenated("").Should().BeFalse();
        PhoneSplitter.LooksConcatenated("  ").Should().BeFalse();
    }

    [Fact]
    public void Split_default_country_code_is_vietnam()
    {
        // Sanity check that the constant hasn't drifted — production behaviour
        // depends on this default for the bulk of the studio's imported clients.
        PhoneSplitter.DefaultCountryCode.Should().Be("+84");
    }
}
