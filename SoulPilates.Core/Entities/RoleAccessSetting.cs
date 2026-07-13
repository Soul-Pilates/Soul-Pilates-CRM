namespace SoulPilates.Core.Entities;

public class RoleAccessSetting
{
    public string RoleKey { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public List<string> EnabledModuleKeys { get; set; } = new();
}
