namespace SoulPilates.Modules.Identity.Contracts;

// ── DTOs ──────────────────────────────────────────────────────────────

public class UpdateNameRequest
{
    public string Name { get; set; } = null!;
}

public class ChangePasswordRequest
{
    public string CurrentPassword { get; set; } = null!;
    public string NewPassword { get; set; } = null!;
}

public class SaveDashboardRequest
{
    public List<SaveDashboardWidget> Widgets { get; set; } = new();
}

public class SaveDashboardWidget
{
    public string WidgetId { get; set; } = null!;
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
}
