using SoulPilates.Modules.Staff.Contracts;
using SoulPilates.Modules.Catalog.Contracts;
using SoulPilates.Modules.StudioRentals.Contracts;

namespace SoulPilates.Modules.StudioRentals.Application;

internal sealed class StudioRentalService(
    IRentalSchedule schedule, IRentalPackages packageQuery, IRentalBilling billing,
    IRentalStaffQuery staffQuery, IProductNameQuery products) : IStudioRentalService
{
    public async Task<StudioRentalDashboardDto> GetDashboardAsync(string? search = null, int classLimit = 50)
    {
        var instructors = await GetInstructorsAsync(search);
        var classes = await GetClassesAsync(classLimit);
        return new StudioRentalDashboardDto
        {
            TotalInstructors = instructors.Count,
            TotalClasses = classes.Count,
            TotalCreditsRemaining = instructors.Sum(i => i.GroupCreditsRemaining + i.PrivateCreditsRemaining),
            Instructors = instructors.ToList(),
            Classes = classes.ToList(),
        };
    }

    public async Task<IReadOnlyList<StudioRentalInstructorDto>> GetInstructorsAsync(string? search = null)
    {
        var staff = await staffQuery.FindInstructorsAsync(search);
        if (staff.Count == 0) return Array.Empty<StudioRentalInstructorDto>();

        var clientIds = staff
            .Where(s => !string.IsNullOrWhiteSpace(s.StudioRentalClientId))
            .Select(s => s.StudioRentalClientId!)
            .Distinct()
            .ToList();
        var packages = clientIds.Count == 0
            ? new List<RentalPackage>()
            : await packageQuery.GetClientPackagesAsync(clientIds);

        var staffIds = staff.Select(s => s.Id!).ToList();
        var sessionsByStaff = await schedule.CountSessionsAsync(staffIds);
        var packageNameById = await PackageNamesAsync(packages);
        var packagesByClient = packages.GroupBy(p => p.ClientId).ToDictionary(g => g.Key, g => g.ToList());

        return staff.Select(s =>
        {
            var linkedClientId = s.StudioRentalClientId ?? string.Empty;
            var clientPackages = packagesByClient.GetValueOrDefault(linkedClientId, new List<RentalPackage>());
            return new StudioRentalInstructorDto
            {
                StaffId = s.Id ?? string.Empty,
                LinkedClientId = linkedClientId,
                Name = s.Name,
                Email = s.Email,
                Phone = s.Phone,
                CreatedAt = s.CreatedAt,
                ClassesRunCount = sessionsByStaff.GetValueOrDefault(s.Id ?? string.Empty, 0),
                GroupCreditsRemaining = clientPackages
                    .Where(p => p.Format == "GROUP" && (p.Status == "ACTIVE" || p.Status == "LOW_BALANCE"))
                    .Sum(p => p.CreditsRemaining),
                PrivateCreditsRemaining = clientPackages
                    .Where(p => p.Format == "PRIVATE" && (p.Status == "ACTIVE" || p.Status == "LOW_BALANCE"))
                    .Sum(p => p.CreditsRemaining),
                Packages = clientPackages
                    .OrderByDescending(p => p.ActivationDate)
                    .Select(p => new StudioRentalPackageDto
                    {
                        Id = p.Id ?? string.Empty,
                        ProductName = packageNameById.GetValueOrDefault(p.Id ?? string.Empty, $"{p.Format} rental credits"),
                        Format = p.Format,
                        TotalCredits = p.TotalCredits,
                        CreditsRemaining = p.CreditsRemaining,
                        Status = p.Status,
                        ActivationDate = p.ActivationDate,
                        ExpiryDate = p.ExpiryDate,
                    }).ToList(),
            };
        }).ToList();
    }

    public async Task<IReadOnlyList<StudioRentalClassDto>> GetClassesAsync(int limit = 50)
    {
        var sessions = await schedule.GetSessionsAsync(Math.Clamp(limit, 1, 200));
        var staffIds = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.FreelanceStaffId))
            .Select(s => s.FreelanceStaffId!)
            .Distinct()
            .ToList();
        var linkedClients = staffIds.Count == 0
            ? new Dictionary<string, string?>()
            : await staffQuery.GetLinkedClientsAsync(staffIds);
        var packageIds = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.FreelancePackageId))
            .Select(s => s.FreelancePackageId!)
            .Distinct()
            .ToList();
        var packages = packageIds.Count == 0
            ? new List<RentalPackage>()
            : await packageQuery.GetPackagesAsync(packageIds);
        var packageNameById = await PackageNamesAsync(packages);
        var invoiceIds = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.FreelanceInvoiceId))
            .Select(s => s.FreelanceInvoiceId!)
            .Distinct()
            .ToList();
        var invoicesById = invoiceIds.Count == 0
            ? new Dictionary<string, RentalInvoice>()
            : await billing.GetInvoicesAsync(invoiceIds);
        var paymentsByInvoice = invoiceIds.Count == 0
            ? new Dictionary<string, decimal>()
            : await billing.GetPaymentsAsync(invoiceIds);

        return sessions.Select(s =>
        {
            invoicesById.TryGetValue(s.FreelanceInvoiceId ?? string.Empty, out var invoice);

            return new StudioRentalClassDto
            {
                SessionId = s.Id ?? string.Empty,
                ClassBlueprintId = s.ClassBlueprintId,
                StaffId = s.FreelanceStaffId ?? string.Empty,
                LinkedClientId = linkedClients.GetValueOrDefault(s.FreelanceStaffId ?? string.Empty),
                ClassName = s.ClassName,
                Format = s.FreelanceFormat ?? s.Format,
                InstructorName = s.InstructorName,
                StartTime = s.StartTime,
                EndTime = s.EndTime,
                Capacity = s.Capacity,
                CurrentBookings = s.CurrentBookings,
                Status = s.Status,
                Headcount = s.FreelanceHeadcount,
                BillingMode = !string.IsNullOrWhiteSpace(s.FreelanceBillingMode)
                    ? s.FreelanceBillingMode!
                    : string.IsNullOrWhiteSpace(s.FreelancePackageId) ? "FIXED_FEE" : "CREDITS",
                PackageId = s.FreelancePackageId,
                PackageName = !string.IsNullOrWhiteSpace(s.FreelancePackageId)
                    ? packageNameById.GetValueOrDefault(s.FreelancePackageId!)
                    : null,
                InvoiceId = s.FreelanceInvoiceId,
                InvoiceNumber = invoice?.InvoiceNumber,
                InvoiceStatus = invoice?.Status,
                ChargeAmount = invoice?.TotalNet ?? s.FreelanceChargeAmount,
                BalanceDue = invoice != null
                    ? Math.Max(0, invoice.TotalNet - paymentsByInvoice.GetValueOrDefault(invoice.Id!, 0m))
                    : null,
            };
        }).ToList();
    }

    private async Task<Dictionary<string, string>> PackageNamesAsync(List<RentalPackage> packages)
    {
        var lineIds = packages.Select(p => p.InvoiceLineId).OfType<string>()
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        var clients = packages.Select(p => p.ClientId).Distinct().ToList();
        var lines = lineIds.Count == 0
            ? new Dictionary<string, string>()
            : await billing.GetLineProductsAsync(clients, lineIds);
        var ids = lines.Values.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        var names = ids.Count == 0 ? new Dictionary<string, string>() : await products.GetNamesAsync(ids);
        return packages.ToDictionary(p => p.Id, p =>
            p.InvoiceLineId != null && lines.TryGetValue(p.InvoiceLineId, out var id)
                && !string.IsNullOrWhiteSpace(id) && names.TryGetValue(id, out var name)
                ? name : $"{p.Format} rental credits");
    }
}
