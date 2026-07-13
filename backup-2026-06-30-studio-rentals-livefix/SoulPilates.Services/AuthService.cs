using MongoDB.Driver;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace SoulPilates.Services;

public class AuthService : IAuthService
{
    private readonly IMongoCollection<User> _users;
    private readonly string _jwtSecret;

    public AuthService(MongoDbContext dbContext, IConfiguration config)
    {
        _users = dbContext.GetCollection<User>("Users");
        _jwtSecret = config["JwtSettings:Secret"] ?? throw new Exception("Jwt secret not found");
    }

    public async Task<LoginResponse?> AuthenticateAsync(LoginRequest request)
    {
        var user = await _users.Find(u => u.Email == request.Email).FirstOrDefaultAsync();
        if (user == null || !PasswordHasher.Verify(request.Password, user.PasswordHash)) return null;

        var tokenHandler = new JwtSecurityTokenHandler();
        var key = Encoding.ASCII.GetBytes(_jwtSecret);

        // Base claims — every authenticated user carries these.
        // P3-S09: instructor users additionally carry a `staff_id`
        // claim so the InstructorController can resolve the linked
        // Staff row without re-querying the Users collection on
        // every request. Conditional emission keeps the token small
        // for Admin/Owner accounts that have no Staff link.
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id ?? ""),
            new(ClaimTypes.Role, user.Role ?? "Instructor"),
            new(ClaimTypes.Email, user.Email),
        };
        if (!string.IsNullOrWhiteSpace(user.StaffId))
            claims.Add(new Claim("staff_id", user.StaffId));

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddDays(7),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
        };

        var token = tokenHandler.CreateToken(tokenDescriptor);

        return new LoginResponse
        {
            Token = tokenHandler.WriteToken(token),
            UserRole = user.Role ?? "Instructor",
            StaffId = user.StaffId,
        };
    }
}
