namespace SoulPilates.Modules.Marketing.Contracts;

public class MetaEventRequest
{
    public string EventName { get; set; } = "";
    public string EventId { get; set; } = "";
    public string? EventSourceUrl { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Fbp { get; set; }
    public string? Fbc { get; set; }
    public decimal? Value { get; set; }
    public string? Currency { get; set; }
    public string? ContentName { get; set; }
    public string? ContentCategory { get; set; }
    public List<string>? ContentIds { get; set; }
}
