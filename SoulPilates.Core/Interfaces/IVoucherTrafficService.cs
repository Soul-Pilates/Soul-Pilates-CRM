using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

public class VoucherRecordRequest
{
    public string LocationKey { get; set; } = "";
    public string PromotionKey { get; set; } = "";
    public string? ClientId { get; set; }
    public string? ClientName { get; set; }
    public string? SocksSkuId { get; set; }   // required when the promotion gives socks
    public string? RecordedByStaffId { get; set; }
}

public class VoucherLocationStat
{
    public string Location { get; set; } = "";
    public int Count { get; set; }
    public int SocksGiven { get; set; }
}

public interface IVoucherTrafficService
{
    Task<(List<VoucherLocation> locations, List<VoucherPromotion> promotions)> GetConfigAsync(CancellationToken ct = default);
    Task SaveConfigAsync(List<VoucherLocation> locations, List<VoucherPromotion> promotions, CancellationToken ct = default);
    Task<VoucherTrafficLog> RecordAsync(VoucherRecordRequest req, CancellationToken ct = default);
    Task<List<VoucherLocationStat>> GetByLocationAsync(DateTime startUtc, DateTime endUtc, CancellationToken ct = default);
}
