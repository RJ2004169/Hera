using Microsoft.AspNetCore.Mvc;
using Hera.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Hera.Core.Permissions;
using Hera.Infrastructure.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Hera.API.Controllers;

[ApiController]
[Route("[controller]")]
[Authorize]
public class MetadataController : ControllerBase
{
    private readonly HeraDbContext _context;
    private readonly IPermissionService _permissionService;

    public MetadataController(HeraDbContext context, IPermissionService permissionService)
    {
        _context = context;
        _permissionService = permissionService;
    }

    private Guid? GetUserId()
    {
        var subject = User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                      ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        return Guid.TryParse(subject, out var userId) ? userId : null;
    }

    /// <summary>
    /// The entities this user can read, which is what the navigation is built from.
    ///
    /// Child-table entities are excluded: they are edited inside their parent's form, never
    /// on their own, so offering one as a destination would be a dead end. Field details are
    /// not returned here — that is what /api/meta/{entity} is for, and it applies
    /// field-level permissions properly.
    /// </summary>
    [HttpGet("entities")]
    public async Task<IActionResult> GetEntities()
    {
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized(new { error = "User ID not found in token" });
        }

        var entities = await _context.EntityDefinitions
            .Include(e => e.Module)
            .AsNoTracking()
            .Where(e => !e.IsChildTable)
            .OrderBy(e => e.Label)
            .ToListAsync();

        var visible = new List<object>();
        foreach (var entity in entities)
        {
            // Which entities exist is itself disclosure, so this list is filtered the same
            // way the data behind it would be.
            var access = await _permissionService.GetAccessAsync(userId.Value, entity.Name);
            if (!access.Allows(PermissionType.Read)) continue;

            visible.Add(new
            {
                name = entity.Name,
                label = entity.Label,
                isSubmittable = entity.IsSubmittable,
                module = entity.Module?.Name,
                canCreate = access.Allows(PermissionType.Create)
            });
        }

        return Ok(new { count = visible.Count, entities = visible });
    }

    [HttpGet("tables")]
    public async Task<IActionResult> GetTables()
    {
        try
        {
            var connection = _context.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync();
            }

            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT table_name
                FROM information_schema.tables
                WHERE table_schema = 'public'
                AND table_name LIKE 'ent_%'
                ORDER BY table_name;";

            using var reader = await command.ExecuteReaderAsync();
            var tables = new List<string>();
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }

            return Ok(new { tables });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
        }
    }
}
