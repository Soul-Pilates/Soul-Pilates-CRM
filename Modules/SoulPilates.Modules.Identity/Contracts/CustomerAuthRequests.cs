namespace SoulPilates.Modules.Identity.Contracts;

// ── Request DTOs ───────────────────────────────────────────────────────────────
public class CustomerRegisterRequest
{
    public string FullName { get; set; } = null!;
    public string Email { get; set; } = null!;
    public string Password { get; set; } = null!;
    public string? Phone { get; set; }

    /// <summary>P2-S13: country dial code with leading +, e.g. <c>"+84"</c>.</summary>
    public string? PhoneCountryCode { get; set; }
}

public class CustomerLoginRequest
{
    public string Email { get; set; } = null!;
    public string Password { get; set; } = null!;
}

public class CustomerProfileRequest
{
    public string FullName { get; set; } = null!;
    public string? Phone { get; set; }
    public string? Country { get; set; }
}

public class OnboardingRequest
{
    public DateTime? DateOfBirth { get; set; }
    public string? MedicalHistory { get; set; }
    public string? ReferralSource { get; set; }
}

public class ForgotPasswordRequest
{
    public string Email { get; set; } = null!;
}

public class ResetPasswordRequest
{
    public string Token { get; set; } = null!;
    public string NewPassword { get; set; } = null!;
}
