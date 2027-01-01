namespace SoulPilates.Modules.Identity.Contracts;

public class ForceChangePasswordRequest
{
    public string NewPassword { get; set; } = null!;
    public string ConfirmPassword { get; set; } = null!;
}
