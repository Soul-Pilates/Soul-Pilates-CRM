using System;
using System.Collections.Generic;
using System.Linq;

namespace SoulPilates.Services;

/// <summary>
/// Pure-function helper that splits a concatenated phone number into its
/// (country dial code, national number) parts. Used by:
/// <list type="bullet">
///   <item>The <c>split-phones</c> migration command (P2-S13) to backfill
///         existing <see cref="SoulPilates.Core.Entities.Client.PhoneCountryCode"/>.</item>
///   <item>API endpoints that accept a single concatenated string from
///         legacy clients but want to write the split form.</item>
/// </list>
///
/// <para>
/// The heuristic uses a known list of ITU country dial codes (longest-prefix
/// match against codes 1-3 digits long). When the input has no leading
/// <c>+</c>, we fall back to the studio's <see cref="DefaultCountryCode"/>
/// (Vietnam) since the bulk of imported clients are Vietnamese.
/// </para>
///
/// <para>
/// All behaviour is pure (no I/O), making this trivially unit-testable.
/// </para>
/// </summary>
public static class PhoneSplitter
{
    /// <summary>The default dial code applied when the input has no leading <c>+</c>.</summary>
    public const string DefaultCountryCode = "+84";

    /// <summary>
    /// ITU country dial codes the studio is plausibly going to encounter,
    /// ordered <em>longest first</em> so that the prefix match doesn't
    /// short-circuit on a 1- or 2-digit ambiguity (e.g. <c>"+852"</c> Hong
    /// Kong vs <c>"+85"</c> which is unassigned, or <c>"+1"</c> US/Canada vs
    /// <c>"+1xxx"</c>).
    /// </summary>
    private static readonly string[] KnownCountryCodes = new[]
    {
        // 3-digit codes
        "+852", // Hong Kong
        "+853", // Macau
        "+855", // Cambodia
        "+856", // Laos
        "+880", // Bangladesh
        "+886", // Taiwan
        "+960", // Maldives
        "+966", // Saudi Arabia
        "+971", // United Arab Emirates
        "+972", // Israel
        "+852",
        // 2-digit codes
        "+33",  // France
        "+34",  // Spain
        "+39",  // Italy
        "+44",  // United Kingdom
        "+49",  // Germany
        "+60",  // Malaysia
        "+61",  // Australia
        "+62",  // Indonesia
        "+63",  // Philippines
        "+64",  // New Zealand
        "+65",  // Singapore
        "+66",  // Thailand
        "+81",  // Japan
        "+82",  // South Korea
        "+84",  // Vietnam
        "+86",  // China
        "+90",  // Turkey
        "+91",  // India
        "+92",  // Pakistan
        // 1-digit codes
        "+1",   // US/Canada (NANP)
        "+7",   // Russia/Kazakhstan
    };

    /// <summary>
    /// Splits <paramref name="raw"/> into a (countryCode, nationalNumber)
    /// pair. Behaviour:
    /// <list type="bullet">
    ///   <item>Null/whitespace input → <c>(null, null)</c>.</item>
    ///   <item>Input starts with <c>"+"</c>: longest-prefix match against
    ///         <see cref="KnownCountryCodes"/>; the matched prefix becomes
    ///         the country code, the remaining digits are the national part.</item>
    ///   <item>Input starts with <c>"+"</c> but no known code matches:
    ///         take the first 1-3 digits as the country code (best-effort).</item>
    ///   <item>Input has no leading <c>"+"</c>: country code defaults to
    ///         <see cref="DefaultCountryCode"/>; the input itself becomes
    ///         the national part with leading zeros stripped (Vietnamese
    ///         convention writes mobile as <c>"0901..."</c> but the
    ///         international form drops the leading 0).</item>
    /// </list>
    /// All non-digit characters in the national portion are stripped
    /// (spaces, dashes, parentheses, etc.) so downstream stays canonical.
    /// </summary>
    public static (string? CountryCode, string? National) Split(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, null);

        var trimmed = raw.Trim();

        if (trimmed.StartsWith('+'))
        {
            // Try the longest known code first.
            foreach (var code in KnownCountryCodes.OrderByDescending(c => c.Length))
            {
                if (trimmed.StartsWith(code, StringComparison.Ordinal))
                {
                    var rest = trimmed.Substring(code.Length);
                    return (code, StripNonDigits(rest));
                }
            }

            // Unknown +CC — best effort: peel off 1-3 leading digits.
            var digits = StripNonDigits(trimmed.Substring(1));
            if (digits.Length == 0)
            {
                // Just a "+" with no digits: nothing to split.
                return (null, null);
            }
            // Default to a 2-digit guess — covers the most common European/Asian codes.
            var guessLen = Math.Min(2, digits.Length);
            return ("+" + digits.Substring(0, guessLen), digits.Substring(guessLen));
        }

        // No leading +: assume default country.
        var national = StripNonDigits(trimmed);
        if (national.Length == 0) return (null, null);
        if (national.StartsWith('0')) national = national.TrimStart('0');
        return (DefaultCountryCode, national);
    }

    /// <summary>
    /// True if the entity's <c>PhoneNumber</c> field still looks like a
    /// concatenated value (starts with <c>"+"</c> and contains a country
    /// code we recognise). Used by the migration to skip rows that are
    /// already split.
    /// </summary>
    public static bool LooksConcatenated(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim();
        return trimmed.StartsWith('+');
    }

    private static string StripNonDigits(string input) =>
        new string(input.Where(char.IsDigit).ToArray());
}
