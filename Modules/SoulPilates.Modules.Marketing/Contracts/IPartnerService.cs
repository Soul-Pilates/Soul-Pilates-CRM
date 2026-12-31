using System.Collections.Generic;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Marketing.Contracts;

public interface IPartnerService
{
    Task<List<Partner>> ByIdsAsync(List<string> ids);
    Task<IEnumerable<Partner>> GetAllPartnersAsync();
    Task<Partner?> GetPartnerByIdAsync(string id);
    Task<Partner> CreatePartnerAsync(Partner partner);
    Task UpdatePartnerAsync(string id, Partner partner);
    Task DeletePartnerAsync(string id);
}
