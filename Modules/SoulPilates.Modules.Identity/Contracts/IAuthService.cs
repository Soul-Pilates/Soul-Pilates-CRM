namespace SoulPilates.Modules.Identity.Contracts;

public interface IAuthService
{
    Task<LoginResponse?> AuthenticateAsync(LoginRequest request);
    Task<bool> ChangePasswordAsync(string userId, string newPassword);
}
