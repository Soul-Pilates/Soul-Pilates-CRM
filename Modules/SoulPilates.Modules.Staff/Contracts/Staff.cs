using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System.Collections.Generic;

namespace SoulPilates.Modules.Staff.Contracts;

public class Staff : BaseEntity
{
    public string Name { get; set; } = null!;
    public string Role { get; set; } = "INSTRUCTOR"; // "INSTRUCTOR", "MANAGER", "RECEPTIONIST", "FREELANCE", "OWNER" (P2-S02)
    public string? Phone { get; set; }
    public string? Email { get; set; }

    // Commission structure
    public string CommissionModel { get; set; } = "PERCENTAGE_TIERED"; // "PERCENTAGE_TIERED", "FIXED_HEADCOUNT", "FIXED_SALARY", "REVENUE_SPLIT"

    /// <summary>
    /// Tier ladder used for <b>private-class commission</b> (per the studio's spreadsheet,
    /// only privates are tiered; group classes pay flat). The percentage of the rung
    /// matching the month's private-class count is applied to private revenue.
    /// Empty list → fall back to <see cref="FlatPrivateCommissionPct"/>.
    /// </summary>
    public List<CommissionTier> Tiers { get; set; } = new();

    /// <summary>
    /// Per-class flat fee paid for each group class taught. Mirrors the sheet's
    /// "Free group class rate" column — distinct from <see cref="FreeGroupClassRate"/>
    /// (used elsewhere as a benefit) by intent: this one is the payable rate.
    /// </summary>
    public decimal GroupFlatRatePerClass { get; set; } = 0;

    /// <summary>
    /// Additional VND-per-head paid on top of <see cref="GroupFlatRatePerClass"/>.
    /// Lets a popular class earn more than an empty one, matching the sheet.
    /// </summary>
    public decimal GroupRatePerHead { get; set; } = 0;

    /// <summary>
    /// True (default) → use <see cref="Tiers"/> for private-class commission.
    /// False → every private class earns <see cref="FlatPrivateCommissionPct"/>.
    /// Per-staff flag because the studio mixes models across instructors.
    /// </summary>
    public bool HasTieredPrivateCommission { get; set; } = true;

    /// <summary>
    /// Fallback private-class commission rate (e.g. <c>0.5m</c> for 50%) used when
    /// <see cref="HasTieredPrivateCommission"/> is false OR <see cref="Tiers"/> is empty.
    /// </summary>
    public decimal FlatPrivateCommissionPct { get; set; } = 0.5m;

    // Flat rate items
    public decimal FreeGroupClassRate { get; set; }   // e.g. 40,000 VND
    public decimal FreePrivateClassRate { get; set; } // e.g. 80,000 VND

    // Fixed per-head
    /// <summary>
    /// Legacy/shared single-rate per-student pay (VND). This is now treated as
    /// the group-class fallback and is also used for private classes when no
    /// private-specific fixed-headcount rates are configured.
    /// </summary>
    public decimal RatePerHead { get; set; }     // VND per student per class

    /// <summary>
    /// Per-student fixed-pay ladder for GROUP classes on the
    /// <c>FIXED_HEADCOUNT</c> commission model. Empty list → fall back to
    /// <see cref="RatePerHead"/> as a single open-ended tier.
    /// </summary>
    public List<HeadcountPayoutTier> HeadcountTiers { get; set; } = new();

    /// <summary>
    /// Optional private-class fixed per-student fallback. When zero and
    /// <see cref="PrivateHeadcountTiers"/> is empty, private classes fall back
    /// to the group/shared <see cref="RatePerHead"/> setting.
    /// </summary>
    public decimal PrivateRatePerHead { get; set; }

    /// <summary>
    /// Optional private-class fixed-pay ladder for the
    /// <c>FIXED_HEADCOUNT</c> commission model. Empty list → fall back to
    /// <see cref="PrivateRatePerHead"/>, then to the legacy/shared
    /// <see cref="HeadcountTiers"/> ladder.
    /// </summary>
    public List<HeadcountPayoutTier> PrivateHeadcountTiers { get; set; } = new();

    /// <summary>
    /// True (default) → walk the ladder marginally (income-tax-bracket style):
    /// each student paid at the rate of the rung their position falls into.
    /// False → the whole class pays one rate — whichever rung the total
    /// student count lands in.
    /// </summary>
    public bool UseMarginalHeadcountTiers { get; set; } = true;

    // Fixed salary / Revenue split
    public decimal BaseSalary { get; set; }      // Permanent monthly base
    public decimal BaseRate { get; set; }        // Flat amount or Revenue split %

    /// <summary>
    /// Month this person's base salary (and, for REVENUE_SPLIT owners, their
    /// commission) begins. Payroll pays nothing for months whose period-end
    /// falls before this date, so a staff member who started mid-year isn't
    /// back-paid for months they weren't employed. Null → always in force.
    /// </summary>
    public DateTime? SalaryEffectiveFrom { get; set; }

    /// <summary>
    /// The month this person was hired. Payroll, commissions, receptionist KPI
    /// bonuses and per-payee rows are all skipped for months whose period-end
    /// falls before this date — so a mid-year hire isn't paid for months they
    /// weren't employed. Null → treated as always employed.
    /// </summary>
    public DateTime? EmploymentStartDate { get; set; }

    /// <summary>
    /// Revenue-based commission ladder (for CommissionModel == "REVENUE_SPLIT").
    /// The rung matching the studio's TOTAL monthly revenue sets the % applied to
    /// that whole revenue. When empty, <see cref="BaseRate"/> is used as a flat %.
    /// e.g. Santino: [{0, 100000000, 0.04}, {100000000, null, 0.05}].
    /// </summary>
    public List<RevenueCommissionTier> RevenueCommissionTiers { get; set; } = new();

    /// <summary>
    /// Additive marketing commission — a tiered % of the studio's total monthly
    /// (paid, ex-VAT) revenue, stacked ON TOP of whatever this person already
    /// earns from their own <see cref="CommissionModel"/>. Unlike
    /// <see cref="RevenueCommissionTiers"/> (which only applies when
    /// CommissionModel == "REVENUE_SPLIT" and replaces per-class pay), this
    /// field works for any active staff member regardless of their commission
    /// model and never replaces anything — it's a bonus line on top.
    /// e.g. Nakko: 0% under 100M, 2% 100-150M, 2.5% 150-200M, 3% 200-250M, 4% 250M+.
    /// </summary>
    public List<RevenueCommissionTier> MarketingCommissionTiers { get; set; } = new();

    // Bank details for payroll
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }

    public bool IsActive { get; set; } = true;

    // ── Customer Booking Portal — Instructor Profile ──
    public string? Bio { get; set; }                             // Short biography (set by admin or instructor)
    public string? PhotoUrl { get; set; }                        // Profile photo (uploaded by admin or instructor user)
    public int YearsExperience { get; set; }                     // Experience years
    public List<string> Specialties { get; set; } = new();       // e.g. ["Posture", "Rehabilitation"]

    // Link to User for auth (optional — staff can exist without a login)
    [BsonRepresentation(BsonType.ObjectId)]
    public string? UserId { get; set; }

    [BsonRepresentation(BsonType.ObjectId)]
    public string? StudioRentalClientId { get; set; }

    /// <summary>
    /// Admin-toggled default on the staff member's individual settings page —
    /// whether they're scored on the Instructor KPI at all. Not all instructors
    /// qualify. <see cref="KpiEligibilityByMonth"/> overrides this per "yyyy-MM"
    /// key for a specific month; months with no override fall back to this flag.
    /// </summary>
    public bool KpiEligible { get; set; } = false;

    /// <summary>Per-month override of <see cref="KpiEligible"/>, keyed "yyyy-MM".</summary>
    public Dictionary<string, bool> KpiEligibilityByMonth { get; set; } = new();
}
