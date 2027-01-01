using SoulPilates.SharedKernel;
namespace SoulPilates.Modules.Payroll.Contracts;

/// <summary>
/// A one-off task added for a specific date (e.g. "film today's promo reel",
/// "place the towel order"), on top of the month's recurring default tasks.
/// Studio-wide for that day — every receptionist sees it and it counts toward
/// that day's completion bonus, exactly like a default task.
/// </summary>
public class ReceptionistDailyCustomTask : BaseEntity
{
    /// <summary>The date this task applies to, "yyyy-MM-dd" (studio-local).</summary>
    public string DateKey { get; set; } = string.Empty;

    public int Year { get; set; }
    public int Month { get; set; }

    /// <summary>Task label shown in the checklist.</summary>
    public string Name { get; set; } = string.Empty;
}
