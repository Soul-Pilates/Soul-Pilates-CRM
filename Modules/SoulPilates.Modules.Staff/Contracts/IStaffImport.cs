namespace SoulPilates.Modules.Staff.Contracts;

public interface IStaffImport
{
    Task InsertStaffAsync(Staff item, CancellationToken ct);
    Task ReplaceStaffAsync(Staff item, CancellationToken ct);
    Task<Staff?> FindByNameAsync(string name, CancellationToken ct);
    Task<Staff?> FindByIdAsync(string id, CancellationToken ct);
    Task<List<Staff>> ListStaffAsync(CancellationToken ct);
    Task<List<StaffRateRevision>> ListRevisionsAsync(string staffId, CancellationToken ct);
    Task ReplaceRevisionsAsync(string staffId, IEnumerable<StaffRateRevision> revisions, CancellationToken ct);
    Task SetCommissionAsync(string id, string model, decimal salary, List<CommissionTier> tiers, CancellationToken ct);
    Task RenameAsync(string id, string name, bool retire, CancellationToken ct);
    Task<List<ILegacyInstructorContract>?> ReadLegacyContractsAsync(CancellationToken ct);
    Task DropLegacyContractsAsync(CancellationToken ct);
    Task<long> CountRevisionsAsync(string id, CancellationToken ct);
    Task ReassignRevisionsAsync(string oldId, string newId, string name, CancellationToken ct);
}

public interface ILegacyInstructorContract
{
    string? InstructorId { get; }
    bool MergeInto(Staff staff);
}
