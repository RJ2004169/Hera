using Hera.Core.Metadata;
using Hera.Core.Permissions;
using Hera.Infrastructure;
using Hera.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Hera.API.Controllers;

/// <summary>
/// The write side of the metadata layer: defining what entities are, rather than editing
/// records within them.
///
/// Gated on <see cref="PermissionType.Administer"/>, which is deliberately separate from
/// Write. Someone who maintains invoices all day should not thereby be able to redefine what
/// an invoice is. Creating a new entity needs the permission granted across all entities,
/// since there is no specific entity to hold it against yet.
/// </summary>
[ApiController]
[Route("api/admin")]
[Authorize]
public class AdminController : ControllerBase
{
    private readonly HeraDbContext _context;
    private readonly IPermissionService _permissions;
    private readonly ISecurityVersionProvider _securityVersion;
    private readonly MetadataService _metadata;

    public AdminController(
        HeraDbContext context,
        IPermissionService permissions,
        ISecurityVersionProvider securityVersion,
        MetadataService metadata)
    {
        _context = context;
        _permissions = permissions;
        _securityVersion = securityVersion;
        _metadata = metadata;
    }

    private Guid? GetUserId()
    {
        var subject = User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                      ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        return Guid.TryParse(subject, out var userId) ? userId : null;
    }

    private IActionResult Denied() => StatusCode(403, new { error = "Access denied" });

    /// <summary>Whether the caller may administer this specific entity.</summary>
    private async Task<bool> CanAdministerAsync(Guid userId, string entityName)
    {
        var access = await _permissions.GetAccessAsync(userId, entityName);
        return access.Allows(PermissionType.Administer);
    }

    /// <summary>
    /// Whether the caller may create entities. Requires the grant to cover all entities
    /// rather than any one of them, since a new entity belongs to none yet.
    /// </summary>
    private async Task<bool> CanCreateEntitiesAsync(Guid userId)
    {
        var roleIds = await _context.UserRoles
            .Where(ur => ur.UserId == userId)
            .Select(ur => ur.RoleId)
            .ToListAsync();

        return await _context.PermissionRules.AnyAsync(r =>
            roleIds.Contains(r.RoleId)
            && r.EntityDefinitionId == null
            && r.FieldDefinitionId == null
            && r.PermissionType == PermissionType.Administer);
    }

    private async Task<EntityDefinition?> FindEntityAsync(string name) =>
        await _context.EntityDefinitions
            .Include(e => e.Fields)
            .FirstOrDefaultAsync(e => e.Name == name);

    // -----------------------------------------------------------------------------
    // Entities
    // -----------------------------------------------------------------------------

    public record CreateEntityRequest(
        string Name,
        string Label,
        Guid ModuleId,
        bool IsSubmittable = false,
        bool IsChildTable = false);

    /// <summary>
    /// POST /api/admin/entities — defines an entity and builds everything it needs to be
    /// usable straight away: table, default form layout, and lifecycle if submittable.
    /// </summary>
    [HttpPost("entities")]
    public async Task<IActionResult> CreateEntity([FromBody] CreateEntityRequest request)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });

        if (!await CanCreateEntitiesAsync(userId.Value)) return Denied();

        var result = await _metadata.CreateEntityAsync(
            request.Name, request.Label, request.ModuleId,
            request.IsSubmittable, request.IsChildTable);

        return result.Success
            ? Created($"/api/meta/{request.Name}", result.Value)
            : BadRequest(new { error = result.Error });
    }

    [HttpGet("modules")]
    public async Task<IActionResult> GetModules()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });
        if (!await CanCreateEntitiesAsync(userId.Value)) return Denied();

        var modules = await _context.Modules
            .AsNoTracking()
            .OrderBy(m => m.SortOrder)
            .Select(m => new { m.Id, m.Name, m.Label })
            .ToListAsync();

        return Ok(new { modules });
    }

    // -----------------------------------------------------------------------------
    // Fields
    // -----------------------------------------------------------------------------

    public record AddFieldRequest(
        string FieldName,
        string Label,
        FieldType FieldType,
        bool IsRequired = false,
        bool InListView = false,
        string? Options = null,
        string? ValidationExpression = null,
        string? DependsOn = null);

    /// <summary>
    /// POST /api/admin/entities/{entity}/fields
    ///
    /// The new field is JSONB-backed, so no DDL runs and the add cannot half-succeed.
    /// </summary>
    [HttpPost("entities/{entity}/fields")]
    public async Task<IActionResult> AddField(string entity, [FromBody] AddFieldRequest request)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });

        var entityDef = await FindEntityAsync(entity);
        if (entityDef == null) return NotFound(new { error = $"Entity '{entity}' not found" });

        if (!await CanAdministerAsync(userId.Value, entity)) return Denied();

        var result = await _metadata.AddFieldAsync(
            entityDef, request.FieldName, request.Label, request.FieldType,
            request.IsRequired, request.InListView, request.Options,
            request.ValidationExpression, request.DependsOn);

        return result.Success
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }

    public record UpdateFieldRequest(
        string? Label = null,
        bool? IsRequired = null,
        bool? InListView = null,
        string? ValidationExpression = null,
        string? DependsOn = null);

    [HttpPatch("entities/{entity}/fields/{fieldName}")]
    public async Task<IActionResult> UpdateField(
        string entity,
        string fieldName,
        [FromBody] UpdateFieldRequest request)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });

        var entityDef = await FindEntityAsync(entity);
        if (entityDef == null) return NotFound(new { error = $"Entity '{entity}' not found" });

        if (!await CanAdministerAsync(userId.Value, entity)) return Denied();

        var result = await _metadata.UpdateFieldAsync(
            entityDef, fieldName, request.Label, request.IsRequired,
            request.InListView, request.ValidationExpression, request.DependsOn);

        return result.Success
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }

    [HttpDelete("entities/{entity}/fields/{fieldName}")]
    public async Task<IActionResult> RemoveField(string entity, string fieldName)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });

        var entityDef = await FindEntityAsync(entity);
        if (entityDef == null) return NotFound(new { error = $"Entity '{entity}' not found" });

        if (!await CanAdministerAsync(userId.Value, entity)) return Denied();

        var result = await _metadata.RemoveFieldAsync(entityDef, fieldName);

        return result.Success
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }

    // -----------------------------------------------------------------------------
    // Permissions
    // -----------------------------------------------------------------------------

    public record GrantRequest(
        Guid RoleId,
        string? Entity,
        PermissionType Permission,
        string? FieldName = null,
        string? ConditionExpression = null);

    [HttpGet("roles")]
    public async Task<IActionResult> GetRoles()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });
        if (!await CanCreateEntitiesAsync(userId.Value)) return Denied();

        var roles = await _context.Roles
            .AsNoTracking()
            .OrderBy(r => r.Name)
            .Select(r => new { r.Id, r.Name, r.IsSystem })
            .ToListAsync();

        return Ok(new { roles });
    }

    /// <summary>
    /// POST /api/admin/permissions — grants a permission to a role.
    ///
    /// Every path that changes permissions bumps the security version. Resolved permissions
    /// are cached for five minutes, so without the bump a revocation would keep being
    /// ignored long after it was made — the kind of failure that looks like nothing at all.
    /// </summary>
    [HttpPost("permissions")]
    public async Task<IActionResult> Grant([FromBody] GrantRequest request)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });

        // Granting rights over any entity is itself an all-entities capability.
        if (!await CanCreateEntitiesAsync(userId.Value)) return Denied();

        if (!await _context.Roles.AnyAsync(r => r.Id == request.RoleId))
        {
            return BadRequest(new { error = "Role not found." });
        }

        EntityDefinition? entityDef = null;
        if (request.Entity != null)
        {
            entityDef = await FindEntityAsync(request.Entity);
            if (entityDef == null)
            {
                return BadRequest(new { error = $"Entity '{request.Entity}' not found." });
            }
        }

        Guid? fieldId = null;
        if (request.FieldName != null)
        {
            if (entityDef == null)
            {
                return BadRequest(new { error = "A field-level grant must name its entity." });
            }

            var field = entityDef.Fields.FirstOrDefault(f => f.FieldName == request.FieldName);
            if (field == null)
            {
                return BadRequest(new { error = $"No field '{request.FieldName}' on '{request.Entity}'." });
            }
            fieldId = field.Id;
        }

        var targetEntityId = entityDef?.Id;
        var exists = await _context.PermissionRules.AnyAsync(r =>
            r.RoleId == request.RoleId
            && r.EntityDefinitionId == targetEntityId
            && r.FieldDefinitionId == fieldId
            && r.PermissionType == request.Permission);

        if (exists)
        {
            return BadRequest(new { error = "That grant already exists." });
        }

        _context.PermissionRules.Add(new PermissionRule
        {
            Id = Guid.NewGuid(),
            RoleId = request.RoleId,
            EntityDefinitionId = targetEntityId,
            FieldDefinitionId = fieldId,
            PermissionType = request.Permission,
            ConditionExpression = request.ConditionExpression,
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow
        });

        await _context.SaveChangesAsync();
        await _securityVersion.BumpAsync();

        return Ok(new { granted = request.Permission.ToString(), entity = request.Entity });
    }

    [HttpDelete("permissions/{id:guid}")]
    public async Task<IActionResult> Revoke(Guid id)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });
        if (!await CanCreateEntitiesAsync(userId.Value)) return Denied();

        var rule = await _context.PermissionRules.FirstOrDefaultAsync(r => r.Id == id);
        if (rule == null) return NotFound(new { error = "Grant not found." });

        _context.PermissionRules.Remove(rule);
        await _context.SaveChangesAsync();

        // A revocation that keeps being ignored for five minutes is the dangerous direction.
        await _securityVersion.BumpAsync();

        return Ok(new { revoked = id });
    }

    [HttpGet("permissions")]
    public async Task<IActionResult> GetGrants([FromQuery] Guid? roleId = null)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });
        if (!await CanCreateEntitiesAsync(userId.Value)) return Denied();

        var query = _context.PermissionRules
            .Include(r => r.Role)
            .Include(r => r.FieldDefinition)
            .AsNoTracking();

        if (roleId.HasValue)
        {
            query = query.Where(r => r.RoleId == roleId.Value);
        }

        var rules = await query.ToListAsync();

        var entityNames = await _context.EntityDefinitions
            .AsNoTracking()
            .ToDictionaryAsync(e => e.Id, e => e.Name);

        return Ok(new
        {
            grants = rules.Select(r => new
            {
                r.Id,
                role = r.Role.Name,
                entity = r.EntityDefinitionId is Guid eid && entityNames.TryGetValue(eid, out var n)
                    ? n
                    : null,
                field = r.FieldDefinition?.FieldName,
                permission = r.PermissionType.ToString(),
                condition = r.ConditionExpression
            })
        });
    }
}
