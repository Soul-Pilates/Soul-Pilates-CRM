using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

internal sealed class RentalQueries(MongoDbContext db) : IRentalQueries
{
    private readonly IMongoCollection<Staff> _staff = db.GetCollection<Staff>("Staff");
    private readonly IMongoCollection<CalendarSession> _sessions = db.GetCollection<CalendarSession>("CalendarSessions");
    private readonly IMongoCollection<ClientPackage> _packages = db.GetCollection<ClientPackage>("ClientPackages");
    private readonly IMongoCollection<Invoice> _invoices = db.GetCollection<Invoice>("Invoices");
    private readonly IMongoCollection<Payment> _payments = db.GetCollection<Payment>("Payments");

    public Task<List<RentalStaff>> FindInstructorsAsync(string? search)
    {
        var fb = Builders<Staff>.Filter;
        var filter = fb.And(
            fb.Eq(s => s.IsActive, true),
            fb.Eq(s => s.Role, "FREELANCE"));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var rx = new MongoDB.Bson.BsonRegularExpression(search.Trim(), "i");
            filter &= fb.Or(
                fb.Regex(s => s.Name, rx),
                fb.Regex(s => s.Email, rx),
                fb.Regex(s => s.Phone, rx));
        }

        return _staff.Find(filter).SortBy(s => s.Name)
            .Project(s => new RentalStaff(s.Id!, s.StudioRentalClientId, s.Name, s.Email, s.Phone, s.CreatedAt))
            .ToListAsync();
    }

    public async Task<Dictionary<string, string?>> GetLinkedClientsAsync(List<string> staffIds) =>
        (await _staff.Find(s => staffIds.Contains(s.Id!)).Project(s => new { s.Id, s.StudioRentalClientId })
            .ToListAsync()).ToDictionary(s => s.Id!, s => s.StudioRentalClientId);

    public async Task<Dictionary<string, int>> CountSessionsAsync(List<string> staffIds) =>
        (await _sessions.Find(s => s.IsFreelance && staffIds.Contains(s.FreelanceStaffId!))
            .Project(s => s.FreelanceStaffId!).ToListAsync())
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

    public Task<List<RentalSession>> GetSessionsAsync(int limit) =>
        _sessions.Find(s => s.IsFreelance).SortByDescending(s => s.StartTime).Limit(limit)
            .Project(s => new RentalSession(s.Id!, s.ClassBlueprintId, s.FreelanceStaffId, s.ClassName,
                s.Format, s.FreelanceFormat, s.InstructorName, s.StartTime, s.EndTime, s.Capacity,
                s.CurrentBookings, s.Status, s.FreelanceHeadcount, s.FreelanceBillingMode,
                s.FreelancePackageId, s.FreelanceInvoiceId, s.FreelanceChargeAmount))
            .ToListAsync();

    public Task<List<RentalPackage>> GetClientPackagesAsync(List<string> clientIds) =>
        ReadPackages(_packages.Find(p => clientIds.Contains(p.ClientId)));

    public Task<List<RentalPackage>> GetPackagesAsync(List<string> packageIds) =>
        ReadPackages(_packages.Find(p => packageIds.Contains(p.Id!)));

    private static Task<List<RentalPackage>> ReadPackages(IFindFluent<ClientPackage, ClientPackage> query) =>
        query.Project(p => new RentalPackage(p.Id!, p.ClientId, p.InvoiceLineId, p.Format, p.TotalCredits,
            p.CreditsRemaining, p.Status, p.ActivationDate, p.ExpiryDate)).ToListAsync();

    public async Task<Dictionary<string, string>> GetLineProductsAsync(List<string> clientIds, List<string> lineIds) =>
        (await _invoices.Find(i => clientIds.Contains(i.ClientId)).Project(i => i.Lines).ToListAsync())
            .SelectMany(lines => lines)
            .Where(l => !string.IsNullOrWhiteSpace(l.Id) && lineIds.Contains(l.Id))
            .GroupBy(l => l.Id!).ToDictionary(g => g.Key, g => g.First().ProductId);

    public async Task<Dictionary<string, RentalInvoice>> GetInvoicesAsync(List<string> ids) =>
        (await _invoices.Find(i => ids.Contains(i.Id!))
            .Project(i => new RentalInvoice(i.Id!, i.InvoiceNumber, i.Status, i.TotalNet)).ToListAsync())
            .ToDictionary(i => i.Id);

    public async Task<Dictionary<string, decimal>> GetPaymentsAsync(List<string> invoiceIds) =>
        (await _payments.Find(p => invoiceIds.Contains(p.InvoiceId))
            .Project(p => new { p.InvoiceId, p.AmountPaid }).ToListAsync())
            .GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.Sum(p => p.AmountPaid));
}
