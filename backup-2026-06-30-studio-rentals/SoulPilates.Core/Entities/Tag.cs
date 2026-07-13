using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Entities;

public class Tag : BaseEntity
{
    public string TagName { get; set; } = null!;
    public string ColorHex { get; set; } = "#cccccc";
}
