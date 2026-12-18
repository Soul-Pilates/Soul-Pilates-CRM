using SoulPilates.Core.Entities;

namespace SoulPilates.Core.DTOs;

public class StaffKpiConfigDto
{
    public string Id { get; set; } = null!;
    public string StaffId { get; set; } = null!;
    public string StaffName { get; set; } = string.Empty;
    public string StaffType { get; set; } = "RECEPTION";
    public int Year { get; set; }
    public int Month { get; set; }
    public string Note { get; set; } = string.Empty;

    public List<KpiTier> HeadcountTiers { get; set; } = new();
    public int HeadcountAchieved { get; set; }
    public List<KpiTier> PackageSalesTiers { get; set; } = new();
    public int PackageSalesAchieved { get; set; }
    public List<KpiTier> GoogleReviewTiers { get; set; } = new();
    public int GoogleReviewAchieved { get; set; }
    public List<CustomKpiItem> CustomKpis { get; set; } = new();

    public decimal MaxKpiAmount { get; set; }
    public List<InstructorKpiCategory> Categories { get; set; } = new();
    public List<KpiTier> ClassCountBonusTiers { get; set; } = new();
    public int ClassesTaughtThisMonth { get; set; }

    // ── Computed ──────────────────────────────────────────────────
    public decimal TotalAchievedAmount { get; set; }
    public decimal CategoryMaxSum { get; set; }
    public bool CategoriesBalanced { get; set; }
}

public class UpdateStaffKpiConfigRequest
{
    public string StaffId { get; set; } = null!;
    public string StaffType { get; set; } = "RECEPTION";
    public int Year { get; set; }
    public int Month { get; set; }
    public string Note { get; set; } = string.Empty;

    public List<KpiTier>? HeadcountTiers { get; set; }
    public int? HeadcountAchieved { get; set; }
    public List<KpiTier>? PackageSalesTiers { get; set; }
    public int? PackageSalesAchieved { get; set; }
    public List<KpiTier>? GoogleReviewTiers { get; set; }
    public int? GoogleReviewAchieved { get; set; }
    public List<CustomKpiItem>? CustomKpis { get; set; }

    public decimal? MaxKpiAmount { get; set; }
    public List<InstructorKpiCategory>? Categories { get; set; }
    public List<KpiTier>? ClassCountBonusTiers { get; set; }
}

public class StaffKpiEligibilityDto
{
    public string StaffId { get; set; } = null!;
    public string StaffName { get; set; } = string.Empty;
    public bool KpiEligible { get; set; }
    public Dictionary<string, bool> KpiEligibilityByMonth { get; set; } = new();
}

public class UpdateStaffKpiEligibilityRequest
{
    public string StaffId { get; set; } = null!;
    public bool? KpiEligible { get; set; }
    /// <summary>"yyyy-MM" -> enabled. Pass a key with null-equivalent removal not supported here; send the full map to replace it.</summary>
    public Dictionary<string, bool>? KpiEligibilityByMonth { get; set; }
}
