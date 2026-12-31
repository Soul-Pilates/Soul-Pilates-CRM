using SoulPilates.Modules.Equipment.Application;
using SoulPilates.Modules.Equipment.Contracts;
using SoulPilates.Modules.Equipment.Domain;

namespace SoulPilates.Tests.Modules.Equipment;

public class EquipmentServiceTests
{
    [Theory]
    [InlineData(null, "old.webp")]
    [InlineData("  ", "old.webp")]
    [InlineData("new.webp", "new.webp")]
    public async Task Edit_preserves_identity_and_creation_date_and_keeps_image_unless_replaced(
        string? image, string expected)
    {
        var created = DateTime.UnixEpoch;
        var repository = new MemoryRepository();
        IEquipmentService service = new EquipmentService(repository);
        var result = await service.UpdateAsync("123", new EquipmentDto
        {
            Id = "ignored", Name = "New", ImageUrl = image, CreatedAt = DateTime.Today
        });
        Assert.Equal("123", result.Id);
        Assert.Equal(created, result.CreatedAt);
        Assert.NotNull(result.UpdatedAt);
        Assert.Equal(expected, result.ImageUrl);
        Assert.Equal(expected, repository.Saved!.ImageUrl);
    }

    private sealed class MemoryRepository : IEquipmentRepository
    {
        public EquipmentItem? Saved { get; private set; }

        public Task<EquipmentItem?> GetByIdAsync(string id, CancellationToken ct) =>
            Task.FromResult<EquipmentItem?>(new() { Id = id, CreatedAt = DateTime.UnixEpoch, ImageUrl = "old.webp" });

        public Task ReplaceAsync(EquipmentItem item, CancellationToken ct)
        {
            Saved = item;
            return Task.CompletedTask;
        }

        public Task InsertAsync(EquipmentItem item, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateImageUrlAsync(string id, string? url, CancellationToken ct) => throw new NotSupportedException();
        public Task<List<EquipmentItem>> GetActiveAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<List<EquipmentItem>> GetAllAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}
