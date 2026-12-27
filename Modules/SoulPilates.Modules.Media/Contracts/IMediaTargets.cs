namespace SoulPilates.Modules.Media.Contracts;

// A null target means the record is missing. An existing target can have no image.
public sealed record MediaTarget(string? ImageUrl);

public interface IMediaTargets
{
    Task<MediaTarget?> GetStaffByIdAsync(string id);
    Task UpdatePhotoUrlAsync(string id, string? url);
    Task<MediaTarget?> GetBlueprintByIdAsync(string id);
    Task UpdateBlueprintImageAsync(string id, string field, string? url);
}
