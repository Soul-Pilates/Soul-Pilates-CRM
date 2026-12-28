using SoulPilates.Modules.Media.Contracts;
using SoulPilates.Modules.Staff.Contracts;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Media.Application;

internal sealed class MediaTargets(IStaffService staff, ISchedulingService scheduling) : IMediaTargets
{
    public async Task<MediaTarget?> GetStaffByIdAsync(string id) =>
        await staff.GetStaffByIdAsync(id) is { } item ? new MediaTarget(item.PhotoUrl) : null;

    public Task UpdatePhotoUrlAsync(string id, string? url) => staff.UpdatePhotoUrlAsync(id, url);

    public async Task<MediaTarget?> GetBlueprintByIdAsync(string id) =>
        await scheduling.GetBlueprintByIdAsync(id) is { } item ? new MediaTarget(item.ImageUrl) : null;

    public Task UpdateBlueprintImageAsync(string id, string field, string? url) =>
        scheduling.UpdateBlueprintImageAsync(id, field, url);
}
