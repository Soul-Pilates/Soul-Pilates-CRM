namespace SoulPilates.Modules.Payroll.Contracts;

using Staff = SoulPilates.Modules.Staff.Contracts.Staff;

public class ReceptionistKpiDashboardDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string MonthLabel { get; set; } = string.Empty;
    public bool KpiEnabled { get; set; }
    public bool IsAdminView { get; set; }
    public string SelectedDateKey { get; set; } = string.Empty;
    public ReceptionistKpiStaffDto Staff { get; set; } = new();
    public List<ReceptionistKpiStaffDto> Receptionists { get; set; } = new();
    public ReceptionistKpiMonthConfigDto MonthConfig { get; set; } = new();
    public decimal BonusPoolAmount { get; set; }
    public decimal TotalUnlockedPercent { get; set; }
    public decimal TotalUnlockedAmount { get; set; }
    public decimal AttendanceCommissionAmount { get; set; }
    public decimal BaseSalaryAmount { get; set; }
    public decimal TotalProjectedPay { get; set; }
    public decimal TeamAttendanceCount { get; set; }
    public decimal TeamAttendanceCommissionPool { get; set; }
    public List<ReceptionistKpiCategoryProgressDto> Categories { get; set; } = new();
    public List<ReceptionistTaskStatusDto> DailyTasks { get; set; } = new();
}

public class ReceptionistKpiStaffDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? PhotoUrl { get; set; }
}

public class ReceptionistKpiMonthConfigDto
{
    public bool KpiEnabled { get; set; } = true;
    public int GoogleReviewCount { get; set; }
    public string Note { get; set; } = string.Empty;
}

public class ReceptionistKpiCategoryProgressDto
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal UnlockedPercent { get; set; }
    public decimal UnlockedAmount { get; set; }
    public string ProgressLabel { get; set; } = string.Empty;
    public string? AdminDetail { get; set; }
    /// <summary>0–100 fill for the progress bar: how far toward the NEXT unreached tier (100 when all reached).</summary>
    public decimal ProgressToNextPercent { get; set; }
    /// <summary>Human hint for the bar, e.g. "3 / 10 packages" or "30% to Tier 1" (redacted categories).</summary>
    public string NextTierLabel { get; set; } = string.Empty;
    public List<ReceptionistKpiTierProgressDto> Tiers { get; set; } = new();
}

public class ReceptionistKpiTierProgressDto
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string GoalLabel { get; set; } = string.Empty;
    public string RewardLabel { get; set; } = string.Empty;
    public bool IsUnlocked { get; set; }
    public string ProgressLabel { get; set; } = string.Empty;
    /// <summary>0–100 fill toward THIS tier's goal (100 once unlocked).</summary>
    public decimal ProgressPercent { get; set; }
}

public class ReceptionistTaskStatusDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    /// <summary>True for a one-off task added just for this date (vs a recurring default task).</summary>
    public bool IsCustom { get; set; }
}

// ── Per-month KPI settings (the full config, auto-carried forward) ──

public class ReceptionistKpiTierDto
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public decimal Goal { get; set; }
    public decimal RewardPercent { get; set; }
}

public class ReceptionistDailyTaskDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}

/// <summary>The complete editable config for one month.</summary>
public class ReceptionistKpiMonthSettingsDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string MonthLabel { get; set; } = string.Empty;
    public bool KpiEnabled { get; set; } = true;
    public decimal BonusPoolAmount { get; set; }
    public decimal DailyTaskCompletionPercent { get; set; }
    public decimal AttendanceCommissionPerHead { get; set; }
    public string AttendanceSplitMode { get; set; } = "EQUAL_ACTIVE";
    public int GoogleReviewCount { get; set; }
    public string Note { get; set; } = string.Empty;
    public List<ReceptionistDailyTaskDto> DailyTasks { get; set; } = new();
    public List<ReceptionistKpiTierDto> RevenueTiers { get; set; } = new();
    public List<ReceptionistKpiTierDto> PackageSalesTiers { get; set; } = new();
    public List<ReceptionistKpiTierDto> GoogleReviewTiers { get; set; } = new();
    /// <summary>True when this month's config was auto-inherited from a prior month (informational).</summary>
    public bool CarriedForward { get; set; }
}

public class UpdateReceptionistMonthSettingsRequest
{
    public int Year { get; set; }
    public int Month { get; set; }
    public bool KpiEnabled { get; set; } = true;
    public decimal BonusPoolAmount { get; set; }
    public decimal DailyTaskCompletionPercent { get; set; }
    public decimal AttendanceCommissionPerHead { get; set; }
    public string AttendanceSplitMode { get; set; } = "EQUAL_ACTIVE";
    public int GoogleReviewCount { get; set; }
    public string Note { get; set; } = string.Empty;
    public List<ReceptionistDailyTaskDto> DailyTasks { get; set; } = new();
    public List<ReceptionistKpiTierDto> RevenueTiers { get; set; } = new();
    public List<ReceptionistKpiTierDto> PackageSalesTiers { get; set; } = new();
    public List<ReceptionistKpiTierDto> GoogleReviewTiers { get; set; } = new();
}

public class ReceptionistCustomTaskDto
{
    public string Id { get; set; } = string.Empty;
    public string DateKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public class AddReceptionistCustomTaskRequest
{
    public string DateKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public class UpdateReceptionistTaskLogRequest
{
    public string? StaffId { get; set; }
    public string DateKey { get; set; } = string.Empty;
    public List<string> CompletedTaskIds { get; set; } = new();
}

public class UpdateReceptionistMonthConfigRequest
{
    public int Year { get; set; }
    public int Month { get; set; }
    public bool KpiEnabled { get; set; } = true;
    public int GoogleReviewCount { get; set; }
    public string Note { get; set; } = string.Empty;
}
