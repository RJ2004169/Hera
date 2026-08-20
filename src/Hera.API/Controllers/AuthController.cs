using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Hera.Auth;
using Hera.Infrastructure;
using System.Security.Cryptography;

namespace Hera.API.Controllers;

[ApiController]
[Route("[controller]")]
public class AuthController : ControllerBase
{
    private readonly HeraDbContext _context;
    private readonly JwtTokenService _tokens;

    public AuthController(HeraDbContext context, JwtTokenService tokens)
    {
        _context = context;
        _tokens = tokens;
    }

    // Note: this endpoint issues tokens directly rather than going through OpenIddict's
    // token endpoint, which is the eventual plan. Worth consolidating so there is one
    // auth path rather than two — see PHASE4_PLAN / architecture notes.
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

        // Verify a hash even when the user does not exist, so the response time does not
        // reveal which emails are registered.
        var hashToCheck = user?.PasswordHash ?? DummyHash;
        var passwordMatches = VerifyPassword(request.Password, hashToCheck);

        if (user == null || !passwordMatches)
        {
            return Unauthorized(new { error = "Invalid credentials" });
        }

        var roles = await _context.UserRoles
            .Where(ur => ur.UserId == user.Id)
            .Include(ur => ur.Role)
            .AsNoTracking()
            .Select(ur => ur.Role.Name)
            .ToListAsync();

        var (token, expiresAt) = _tokens.Issue(user.Id, user.Email, roles);

        return Ok(new
        {
            token,
            expiresAt,
            user = new { user.Id, user.Email }
        });
    }

    /// <summary>A well-formed hash that no password matches, for the timing-equalising path.</summary>
    private static readonly string DummyHash =
        Convert.ToBase64String(new byte[16]) + ":" + Convert.ToBase64String(new byte[20]);

    private static bool VerifyPassword(string password, string hash)
    {
        try
        {
            var parts = hash.Split(':');
            if (parts.Length != 2) return false;

            var salt = Convert.FromBase64String(parts[0]);
            var storedHash = Convert.FromBase64String(parts[1]);

            using var derive = new Rfc2898DeriveBytes(password, salt, 10000, HashAlgorithmName.SHA256);
            var computed = derive.GetBytes(20);

            return CryptographicOperations.FixedTimeEquals(computed, storedHash);
        }
        catch
        {
            return false;
        }
    }
}

public class LoginRequest
{
    public string Email { get; set; } = null!;
    public string Password { get; set; } = null!;
}
