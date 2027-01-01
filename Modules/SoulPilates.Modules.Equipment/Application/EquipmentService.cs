using SoulPilates.Modules.Equipment.Contracts;
using SoulPilates.Modules.Equipment.Domain;

namespace SoulPilates.Modules.Equipment.Application;

internal sealed class EquipmentService(IEquipmentRepository repository) : IEquipmentService
{
    public async Task<List<EquipmentDto>> GetAllAsync(CancellationToken ct) =>
        (await repository.GetAllAsync(ct)).ConvertAll(ToDto);

    public async Task<List<EquipmentDto>> GetActiveAsync(CancellationToken ct) =>
        (await repository.GetActiveAsync(ct)).ConvertAll(ToDto);

    public async Task<EquipmentDto?> GetByIdAsync(string id, CancellationToken ct) =>
        await repository.GetByIdAsync(id, ct) is { } item ? ToDto(item) : null;

    public async Task<EquipmentDto> CreateAsync(EquipmentDto item, CancellationToken ct)
    {
        var document = new EquipmentItem { Id = item.Id, ImageUrl = item.ImageUrl };
        Apply(document, item);
        await repository.InsertAsync(document, ct);
        return ToDto(document);
    }

    public async Task<EquipmentDto> UpdateAsync(string id, EquipmentDto update, CancellationToken ct)
    {
        var document = await repository.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Equipment '{id}' not found.");

        Apply(document, update);
        document.UpdatedAt = DateTime.UtcNow;
        await repository.ReplaceAsync(document, ct);
        return ToDto(document);
    }

    public Task DeleteAsync(string id, CancellationToken ct) => repository.DeleteAsync(id, ct);

    public Task UpdateImageUrlAsync(string id, string? url, CancellationToken ct) =>
        repository.UpdateImageUrlAsync(id, url, ct);

    private static void Apply(EquipmentItem item, EquipmentDto input)
    {
        item.Name = input.Name;
        item.Description = input.Description;
        item.SortOrder = input.SortOrder;
        item.IsActive = input.IsActive;
        // A blank URL on edit preserves the image. Only the media endpoint clears it.
        if (!string.IsNullOrWhiteSpace(input.ImageUrl))
            item.ImageUrl = input.ImageUrl;
    }

    private static EquipmentDto ToDto(EquipmentItem item) => new()
    {
        Id = item.Id, CreatedAt = item.CreatedAt, UpdatedAt = item.UpdatedAt,
        Name = item.Name, Description = item.Description, ImageUrl = item.ImageUrl,
        SortOrder = item.SortOrder, IsActive = item.IsActive
    };
}
