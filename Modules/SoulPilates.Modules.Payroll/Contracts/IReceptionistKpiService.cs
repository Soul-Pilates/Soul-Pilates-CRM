namespace SoulPilates.Modules.Payroll.Contracts;

public interface IReceptionistKpiService
{
    static readonly DateTime ReceptionEarliestMonth = new(2027, 1, 1);
    Task<ReceptionistKpiDashboardDto> GetDashboardAsync(
        int year,
        int month,
        string? staffId,
        string? selectedDateKey,
        bool isAdminView,
        CancellationToken ct = default);

    Task<ReceptionistKpiMonthConfigDto> UpsertMonthConfigAsync(
        UpdateReceptionistMonthConfigRequest request,
        CancellationToken ct = default);

    Task<ReceptionistKpiMonthSettingsDto> GetMonthSettingsAsync(int year, int month, CancellationToken ct = default);

    Task<ReceptionistKpiMonthSettingsDto> UpsertMonthSettingsAsync(
        UpdateReceptionistMonthSettingsRequest request,
        CancellationToken ct = default);

    Task<List<ReceptionistCustomTaskDto>> GetCustomTasksAsync(string dateKey, CancellationToken ct = default);

    Task<ReceptionistCustomTaskDto> AddCustomTaskAsync(AddReceptionistCustomTaskRequest request, CancellationToken ct = default);

    Task<bool> DeleteCustomTaskAsync(string id, CancellationToken ct = default);

    Task<List<string>> UpdateDailyTaskLogAsync(
        string staffId,
        string dateKey,
        IEnumerable<string> completedTaskIds,
        CancellationToken ct = default);

    Task ApplyReceptionistCompToPayablesAsync(int year, int month, CancellationToken ct = default);
}
