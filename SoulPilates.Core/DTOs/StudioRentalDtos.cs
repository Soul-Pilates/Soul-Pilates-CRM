using System;
using System.Collections.Generic;

namespace SoulPilates.Core.DTOs;

public sealed class StudioRentalPackageDto
{
    public string Id { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string Format { get; set; } = "GROUP";
    public int TotalCredits { get; set; }
    public int CreditsRemaining { get; set; }
    public string Status { get; set; } = "ACTIVE";
    public DateTime ActivationDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
}

public sealed class StudioRentalInstructorDto
{
    public string StaffId { get; set; } = string.Empty;
    public string LinkedClientId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public DateTime CreatedAt { get; set; }
    public int ClassesRunCount { get; set; }
    public int GroupCreditsRemaining { get; set; }
    public int PrivateCreditsRemaining { get; set; }
    public List<StudioRentalPackageDto> Packages { get; set; } = new();
}

public sealed class StudioRentalClassDto
{
    public string SessionId { get; set; } = string.Empty;
    public string? ClassBlueprintId { get; set; }
    public string StaffId { get; set; } = string.Empty;
    public string? LinkedClientId { get; set; }
    public string ClassName { get; set; } = string.Empty;
    public string Format { get; set; } = "GROUP";
    public string InstructorName { get; set; } = string.Empty;
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public int Capacity { get; set; }
    public int CurrentBookings { get; set; }
    public string Status { get; set; } = "SCHEDULED";
    public int? Headcount { get; set; }
    public string BillingMode { get; set; } = "FIXED_FEE";
    public string? PackageId { get; set; }
    public string? PackageName { get; set; }
    public string? InvoiceId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? InvoiceStatus { get; set; }
    public decimal? ChargeAmount { get; set; }
    public decimal? BalanceDue { get; set; }
}

public sealed class StudioRentalDashboardDto
{
    public int TotalInstructors { get; set; }
    public int TotalClasses { get; set; }
    public int TotalCreditsRemaining { get; set; }
    public List<StudioRentalInstructorDto> Instructors { get; set; } = new();
    public List<StudioRentalClassDto> Classes { get; set; } = new();
}

public sealed class StudioRentalFinalizeResultDto
{
    public int Headcount { get; set; }
    public string BillingMode { get; set; } = "FIXED_FEE";
    public bool UsedCredits { get; set; }
    public bool RequiresCheckout { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? ClientId { get; set; }
    public string? ClientName { get; set; }
    public string? InvoiceId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? InvoiceStatus { get; set; }
    public decimal ChargeAmount { get; set; }
    public decimal BalanceDue { get; set; }
}
