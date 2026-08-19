using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Hera.Core.Auth;
using Hera.Infrastructure;
using System.Security.Cryptography;
using System.Text;

namespace Hera.API.Controllers;

[ApiController]
[Route("[controller]")]
public class AuthController : ControllerBase
{
    private readonly HeraDbContext _context;

    public AuthController(HeraDbContext context)
    {
        _context = context;
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new { error = "Email and password required" });
        }

        var user = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email == request.Email && u.IsActive);

        if (user == null || !VerifyPassword(request.Password, user.PasswordHash))
        {
            return Unauthorized(new { error = "Invalid credentials" });
        }

        var userRoles = await _context.UserRoles
            .Where(ur => ur.UserId == user.Id)
            .Include(ur => ur.Role)
            .AsNoTracking()
            .ToListAsync();

        var token = GenerateToken(user, userRoles.Select(ur => ur.Role.Name).ToList());

        return Ok(new { token, user = new { user.Id, user.Email } });
    }

    private string GenerateToken(User user, List<string> roles)
    {
        // For Phase 0, return a simple JWT-like token
        // In a real implementation, use System.IdentityModel.Tokens.Jwt
        var claims = new List<string>
        {
            $"sub={user.Id}",
            $"email={user.Email}",
            $"iat={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}"
        };

        foreach (var role in roles)
        {
            claims.Add($"role={role}");
        }

        return Base64Encode(string.Join("|", claims));
    }

    private bool VerifyPassword(string password, string hash)
    {
        try
        {
            var parts = hash.Split(':');
            if (parts.Length != 2) return false;

            var salt = Convert.FromBase64String(parts[0]);
            var storedHash = parts[1];

            using (var rfc2898DeriveBytes = new Rfc2898DeriveBytes(password, salt, 10000, HashAlgorithmName.SHA256))
            {
                var computedHash = Convert.ToBase64String(rfc2898DeriveBytes.GetBytes(20));
                return storedHash == computedHash;
            }
        }
        catch
        {
            return false;
        }
    }

    private string Base64Encode(string plainText)
    {
        var plainTextBytes = Encoding.UTF8.GetBytes(plainText);
        return Convert.ToBase64String(plainTextBytes);
    }
}

public class LoginRequest
{
    public string Email { get; set; } = null!;
    public string Password { get; set; } = null!;
}
