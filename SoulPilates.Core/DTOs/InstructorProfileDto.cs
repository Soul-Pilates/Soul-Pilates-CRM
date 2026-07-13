namespace SoulPilates.Core.DTOs;

/// <summary>
/// P3-S09 — redacted projection of <see cref="SoulPilates.Core.Entities.Staff"/>
/// for the <c>GET /api/instructor/me</c> endpoint. Mirrors only the
/// instructor's identity surface — Name, Role label, Email, Phone.
///
/// <para>
/// Explicitly omits commission/tier/rate fields. Earnings and
/// commission breakdown will live on a separate, intentionally-gated
/// endpoint in P3-S10 with explicit owner-side consent UX (so an
/// instructor cannot accidentally see another instructor's terms
/// even if the role check fails).
/// </para>
/// </summary>
public class InstructorProfileDto
{
    public string StaffId { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string Role { get; set; } = null!;
    public string? Email { get; set; }
    public string? Phone { get; set; }
}
