using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System.Collections.Generic;

namespace SoulPilates.Modules.Identity.Contracts;

/// <summary>
/// A single user's customised admin dashboard: which widgets are shown and
/// where they sit on the Gridstack grid. One document per user (keyed by
/// <see cref="UserId"/>). Absence of a document means "use the role default".
/// </summary>
public class DashboardLayout : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string UserId { get; set; } = null!;

    /// <summary>Placed widgets, in grid coordinates.</summary>
    public List<DashboardWidgetPlacement> Widgets { get; set; } = new();
}

/// <summary>Position + size of one widget on the 12-column Gridstack grid.</summary>
public class DashboardWidgetPlacement
{
    /// <summary>Stable widget id from the catalog (e.g. "revenue-kpi").</summary>
    public string WidgetId { get; set; } = null!;
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; } = 4;
    public int H { get; set; } = 2;
}
