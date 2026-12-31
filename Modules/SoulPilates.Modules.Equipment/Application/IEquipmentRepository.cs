using SoulPilates.Modules.Equipment.Domain;

namespace SoulPilates.Modules.Equipment.Application;

internal interface IEquipmentRepository
{
    Task<List<EquipmentItem>> GetAllAsync(CancellationToken ct);
    Task<List<EquipmentItem>> GetActiveAsync(CancellationToken ct);
    Task<EquipmentItem?> GetByIdAsync(string id, CancellationToken ct);
    Task InsertAsync(EquipmentItem item, CancellationToken ct);
    Task ReplaceAsync(EquipmentItem item, CancellationToken ct);
    Task DeleteAsync(string id, CancellationToken ct);
    Task UpdateImageUrlAsync(string id, string? url, CancellationToken ct);
}
