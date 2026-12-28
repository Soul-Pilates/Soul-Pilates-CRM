namespace SoulPilates.Modules.StudioRentals.Contracts;

public sealed class CreateStudioRentalInstructorRequest
{
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? Email { get; set; }
}
