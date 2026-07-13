using System.Collections.Generic;
using System.Threading.Tasks;
using SoulPilates.Core.DTOs;

namespace SoulPilates.Core.Interfaces;

public interface IStudioRentalService
{
    Task<StudioRentalDashboardDto> GetDashboardAsync(string? search = null, int classLimit = 50);
    Task<IReadOnlyList<StudioRentalInstructorDto>> GetInstructorsAsync(string? search = null);
    Task<IReadOnlyList<StudioRentalClassDto>> GetClassesAsync(int limit = 50);
}
