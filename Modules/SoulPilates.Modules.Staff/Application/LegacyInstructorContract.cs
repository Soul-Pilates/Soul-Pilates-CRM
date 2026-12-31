using MongoDB.Bson;
using SoulPilates.Modules.Staff.Contracts;

namespace SoulPilates.Modules.Staff.Application;

using Staff = SoulPilates.Modules.Staff.Contracts.Staff;

internal sealed class LegacyInstructorContract(BsonDocument legacy) : ILegacyInstructorContract
{
    public string? InstructorId => legacy.GetValue("InstructorId", BsonNull.Value) switch
    {
        BsonObjectId id => id.Value.ToString(),
        BsonString text when ObjectId.TryParse(text.Value, out _) => text.Value,
        _ => null
    };

    /// <summary>
    /// Copies legacy fields onto the Staff row, only filling in fields that are
    /// at their .NET default on Staff. Returns true if any field was set.
    /// </summary>
    public bool MergeInto(Staff staff)
    {
        var changed = false;

        if (staff.BaseSalary == 0 && legacy.TryGetValue("BaseSalary", out var bs) && TryDecimal(bs, out var bsDec))
        { staff.BaseSalary = bsDec; changed = true; }

        if (staff.GroupFlatRatePerClass == 0 && legacy.TryGetValue("GroupFlatRatePerClass", out var gfr) && TryDecimal(gfr, out var gfrDec))
        { staff.GroupFlatRatePerClass = gfrDec; changed = true; }

        if (staff.GroupRatePerHead == 0 && legacy.TryGetValue("GroupRatePerHead", out var grh) && TryDecimal(grh, out var grhDec))
        { staff.GroupRatePerHead = grhDec; changed = true; }

        if (legacy.TryGetValue("HasTieredPrivateCommission", out var hasTier) && hasTier.IsBoolean)
        { staff.HasTieredPrivateCommission = hasTier.AsBoolean; changed = true; }

        if (staff.FlatPrivateCommissionPct == 0.5m
            && legacy.TryGetValue("FlatPrivateCommissionPct", out var flat) && TryDecimal(flat, out var flatDec))
        { staff.FlatPrivateCommissionPct = flatDec; changed = true; }

        // Tier ladder rename: PrivateTiers → Tiers. Always overwrite if the legacy
        // doc carries tiers — tiers are the most authoritative payroll-shape data.
        if (legacy.TryGetValue("PrivateTiers", out var tiersValue) && tiersValue.IsBsonArray)
        {
            var tiers = new List<CommissionTier>();
            foreach (var t in tiersValue.AsBsonArray)
            {
                if (!t.IsBsonDocument) continue;
                var td = t.AsBsonDocument;
                tiers.Add(new CommissionTier
                {
                    MinClasses = td.GetValue("MinClasses", 0).ToInt32(),
                    MaxClasses = td.TryGetValue("MaxClasses", out var mx) && !mx.IsBsonNull ? mx.ToInt32() : null,
                    CommissionPercentage = TryDecimal(td.GetValue("CommissionPercentage", 0), out var pc) ? pc : 0,
                });
            }
            if (tiers.Count > 0)
            {
                staff.Tiers = tiers;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Decimal-tolerant Bson reader (Mongo can store currency as Double, Decimal128, Int32, or Int64).</summary>
    private static bool TryDecimal(BsonValue v, out decimal d)
    {
        switch (v.BsonType)
        {
            case BsonType.Decimal128: d = (decimal)v.AsDecimal128; return true;
            case BsonType.Double:     d = (decimal)v.AsDouble;     return true;
            case BsonType.Int32:      d = v.AsInt32;               return true;
            case BsonType.Int64:      d = v.AsInt64;               return true;
            default:                  d = 0;                        return false;
        }
    }
}
