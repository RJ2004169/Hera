using Microsoft.AspNetCore.Mvc;
using Hera.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hera.API.Controllers;

[ApiController]
[Route("[controller]")]
public class DebugController : ControllerBase
{
    private readonly HeraDbContext _context;

    public DebugController(HeraDbContext context)
    {
        _context = context;
    }

    [HttpGet("users")]
    public async Task<IActionResult> GetUsers()
    {
        var users = await _context.Users.ToListAsync();
        return Ok(new { count = users.Count, users });
    }

    [HttpGet("roles")]
    public async Task<IActionResult> GetRoles()
    {
        var roles = await _context.Roles.ToListAsync();
        return Ok(new { count = roles.Count, roles });
    }

    [HttpPost("seed")]
    public async Task<IActionResult> Seed()
    {
        // Clear existing data
        var users = await _context.Users.ToListAsync();
        var roles = await _context.Roles.ToListAsync();

        if (users.Any() || roles.Any())
        {
            _context.Users.RemoveRange(users);
            _context.Roles.RemoveRange(roles);
            await _context.SaveChangesAsync();
        }

        // Create admin role
        var adminRole = new Hera.Core.Auth.Role
        {
            Id = Guid.NewGuid(),
            Name = "Admin",
            IsSystem = true
        };

        _context.Roles.Add(adminRole);
        await _context.SaveChangesAsync();

        // Create admin user
        var adminUser = new Hera.Core.Auth.User
        {
            Id = Guid.NewGuid(),
            Email = "admin@hera.local",
            PasswordHash = HashPassword("admin123"),
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow
        };

        _context.Users.Add(adminUser);
        await _context.SaveChangesAsync();

        // Assign role
        _context.UserRoles.Add(new Hera.Core.Auth.UserRole
        {
            UserId = adminUser.Id,
            RoleId = adminRole.Id
        });
        await _context.SaveChangesAsync();

        return Ok(new { message = "Seeded successfully", userId = adminUser.Id, roleId = adminRole.Id });
    }

    private string HashPassword(string password)
    {
        var salt = new byte[16];
        using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
        {
            rng.GetBytes(salt);
        }
        using (var rfc2898DeriveBytes = new System.Security.Cryptography.Rfc2898DeriveBytes(password, salt, 10000, System.Security.Cryptography.HashAlgorithmName.SHA256))
        {
            var hash = Convert.ToBase64String(rfc2898DeriveBytes.GetBytes(20));
            return Convert.ToBase64String(salt) + ":" + hash;
        }
    }
}
