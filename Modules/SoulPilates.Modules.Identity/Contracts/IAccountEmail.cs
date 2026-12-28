namespace SoulPilates.Modules.Identity.Contracts;

public interface IAccountEmail
{
    Task SendVerificationEmailAsync(string toEmail, string fullName, string token);
    // The caller persists the token and expiry before requesting delivery.
    Task SendPasswordResetEmailAsync(string toEmail, string fullName, string token);
    Task SendActivationEmailAsync(string toEmail, string fullName, string token);
}
