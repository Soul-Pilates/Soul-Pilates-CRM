namespace SoulPilates.Modules.Administration.Contracts;

public class ReceptionistDailyTaskDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}
