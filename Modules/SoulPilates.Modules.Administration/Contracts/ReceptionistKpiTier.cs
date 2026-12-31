namespace SoulPilates.Modules.Administration.Contracts;

public class ReceptionistKpiTier
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = string.Empty;
    public decimal Goal { get; set; }
    public decimal RewardPercent { get; set; }
}
