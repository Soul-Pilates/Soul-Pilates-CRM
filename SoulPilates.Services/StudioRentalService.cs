using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SoulPilates.Services;

public class StudioRentalService : IStudioRentalService
{
    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<ClientPackage> _packages;
    private readonly IMongoCollection<Invoice> _invoices;
    private readonly IMongoCollection<Payment> _payments;
    private readonly IMongoCollection<Product> _products;

    public StudioRentalService(MongoDbContext dbContext)
    {
        _staff = dbContext.GetCollection<Staff>("Staff");
        _sessions = dbContext.GetCollection<CalendarSession>("CalendarSessions");
        _packages = dbContext.GetCollection<ClientPackage>("ClientPackages");
        _invoices = dbContext.GetCollection<Invoice>("Invoices");
        _payments = dbContext.GetCollection<Payment>("Payments");
        _products = dbContext.GetCollection<Product>("Products");
    }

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

        var staff = await _staff.Find(filter).SortBy(s => s.Name).ToListAsync();
        if (staff.Count == 0) return Array.Empty<StudioRentalInstructorDto>();

        var clientIds = staff
            .Where(s => !string.IsNullOrWhiteSpace(s.StudioRentalClientId))
            .Select(s => s.StudioRentalClientId!)
            .Distinct()
            .ToList();
        var packages = clientIds.Count == 0
            ? new List<ClientPackage>()
            : await _packages.Find(p => clientIds.Contains(p.ClientId)).ToListAsync();

        var staffIds = staff.Select(s => s.Id!).ToList();
        var sessions = await _sessions
            .Find(s => s.IsFreelance && staffIds.Contains(s.FreelanceStaffId!))
            .ToListAsync();

        var invoiceLineIds = packages
            .Where(p => !string.IsNullOrWhiteSpace(p.InvoiceLineId))
            .Select(p => p.InvoiceLineId!)
            .Distinct()
            .ToList();
        var invoiceLineMap = new Dictionary<string, InvoiceLine>();
        if (invoiceLineIds.Count > 0)
        {
            var invoices = await _invoices.Find(i => clientIds.Contains(i.ClientId)).ToListAsync();
            invoiceLineMap = invoices
                .SelectMany(i => i.Lines)
                .Where(l => !string.IsNullOrWhiteSpace(l.Id) && invoiceLineIds.Contains(l.Id!))
                .GroupBy(l => l.Id!)
                .ToDictionary(g => g.Key, g => g.First());
        }
        var productIds = invoiceLineMap.Values
            .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
            .Select(l => l.ProductId!)
            .Distinct()
            .ToList();
        var productMap = productIds.Count == 0
            ? new Dictionary<string, string>()
            : (await _products.Find(p => productIds.Contains(p.Id!)).ToListAsync())
                .ToDictionary(p => p.Id!, p => p.Name);
        var packagesByClient = packages.GroupBy(p => p.ClientId).ToDictionary(g => g.Key, g => g.ToList());
        var packageNameById = packages.ToDictionary(
            p => p.Id ?? string.Empty,
            p =>
            {
                if (!string.IsNullOrWhiteSpace(p.InvoiceLineId)
                    && invoiceLineMap.TryGetValue(p.InvoiceLineId!, out var line)
                    && !string.IsNullOrWhiteSpace(line.ProductId)
                    && productMap.TryGetValue(line.ProductId!, out var productName))
                {
                    return productName;
                }

                return $"{p.Format} rental credits";
            });
        var sessionsByStaff = sessions.GroupBy(s => s.FreelanceStaffId ?? string.Empty).ToDictionary(g => g.Key, g => g.Count());

        return staff.Select(s =>
        {
            var linkedClientId = s.StudioRentalClientId ?? string.Empty;
            var clientPackages = packagesByClient.GetValueOrDefault(linkedClientId, new List<ClientPackage>());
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
        if (limit < 1) limit = 1;
        if (limit > 200) limit = 200;

        var sessions = await _sessions.Find(s => s.IsFreelance)
            .SortByDescending(s => s.StartTime)
            .Limit(limit)
            .ToListAsync();
        var staffIds = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.FreelanceStaffId))
            .Select(s => s.FreelanceStaffId!)
            .Distinct()
            .ToList();
        var staffById = staffIds.Count == 0
            ? new Dictionary<string, Staff>()
            : (await _staff.Find(s => staffIds.Contains(s.Id!)).ToListAsync())
                .ToDictionary(s => s.Id!, s => s);
        var packageIds = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.FreelancePackageId))
            .Select(s => s.FreelancePackageId!)
            .Distinct()
            .ToList();
        var packages = packageIds.Count == 0
            ? new List<ClientPackage>()
            : await _packages.Find(p => packageIds.Contains(p.Id!)).ToListAsync();
        var invoiceLineIds = packages
            .Where(p => !string.IsNullOrWhiteSpace(p.InvoiceLineId))
            .Select(p => p.InvoiceLineId!)
            .Distinct()
            .ToList();
        var clientIds = packages
            .Select(p => p.ClientId)
            .Distinct()
            .ToList();
        var invoiceLineMap = new Dictionary<string, InvoiceLine>();
        if (invoiceLineIds.Count > 0 && clientIds.Count > 0)
        {
            var invoices = await _invoices.Find(i => clientIds.Contains(i.ClientId)).ToListAsync();
            invoiceLineMap = invoices
                .SelectMany(i => i.Lines)
                .Where(l => !string.IsNullOrWhiteSpace(l.Id) && invoiceLineIds.Contains(l.Id!))
                .GroupBy(l => l.Id!)
                .ToDictionary(g => g.Key, g => g.First());
        }
        var productIds = invoiceLineMap.Values
            .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
            .Select(l => l.ProductId!)
            .Distinct()
            .ToList();
        var productMap = productIds.Count == 0
            ? new Dictionary<string, string>()
            : (await _products.Find(p => productIds.Contains(p.Id!)).ToListAsync())
                .ToDictionary(p => p.Id!, p => p.Name);
        var packageNameById = packages.ToDictionary(
            p => p.Id ?? string.Empty,
            p =>
            {
                if (!string.IsNullOrWhiteSpace(p.InvoiceLineId)
                    && invoiceLineMap.TryGetValue(p.InvoiceLineId!, out var line)
                    && !string.IsNullOrWhiteSpace(line.ProductId)
                    && productMap.TryGetValue(line.ProductId!, out var productName))
                {
                    return productName;
                }

                return $"{p.Format} rental credits";
            });
        var invoiceIds = sessions
            .Where(s => !string.IsNullOrWhiteSpace(s.FreelanceInvoiceId))
            .Select(s => s.FreelanceInvoiceId!)
            .Distinct()
            .ToList();
        var invoicesById = invoiceIds.Count == 0
            ? new Dictionary<string, Invoice>()
            : (await _invoices.Find(i => invoiceIds.Contains(i.Id!)).ToListAsync())
                .ToDictionary(i => i.Id!, i => i);
        var paymentsByInvoice = invoiceIds.Count == 0
            ? new Dictionary<string, decimal>()
            : (await _payments.Find(p => invoiceIds.Contains(p.InvoiceId)).ToListAsync())
                .GroupBy(p => p.InvoiceId)
                .ToDictionary(g => g.Key, g => g.Sum(p => p.AmountPaid));

        return sessions.Select(s =>
        {
            staffById.TryGetValue(s.FreelanceStaffId ?? string.Empty, out var rentalStaff);
            invoicesById.TryGetValue(s.FreelanceInvoiceId ?? string.Empty, out var invoice);

            return new StudioRentalClassDto
            {
                SessionId = s.Id ?? string.Empty,
                ClassBlueprintId = s.ClassBlueprintId,
                StaffId = s.FreelanceStaffId ?? string.Empty,
                LinkedClientId = rentalStaff?.StudioRentalClientId,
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
                    ? packageNameById.GetValueOrDefault(s.FreelancePackageId!, null)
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
}
