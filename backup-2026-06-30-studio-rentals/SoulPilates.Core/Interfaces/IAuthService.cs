using SoulPilates.Core.DTOs;

namespace SoulPilates.Core.Interfaces;

public interface IAuthService
{
    Task<LoginResponse?> AuthenticateAsync(LoginRequest request);
}
