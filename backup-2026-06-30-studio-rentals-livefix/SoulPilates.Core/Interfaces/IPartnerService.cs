using SoulPilates.Core.Entities;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SoulPilates.Core.Interfaces;

public interface IPartnerService
{
    Task<IEnumerable<Partner>> GetAllPartnersAsync();
    Task<Partner?> GetPartnerByIdAsync(string id);
    Task<Partner> CreatePartnerAsync(Partner partner);
    Task UpdatePartnerAsync(string id, Partner partner);
    Task DeletePartnerAsync(string id);
}
