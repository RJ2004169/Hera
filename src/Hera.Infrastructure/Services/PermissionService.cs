using Hera.Core.Auth;
using Hera.Core.Metadata;
using Hera.Core.Permissions;
using Microsoft.EntityFrameworkCore;

namespace Hera.Infrastructure.Services;

public interface IPermissionService
{
    Task<bool> CanRead(Guid userId, string entityName);
    Task<bool> CanWrite(Guid userId, string entityName);
    Task<bool> CanCreate(Guid userId, string entityName);
    Task<bool> CanDelete(Guid userId, string entityName);
    Task<bool> CanSubmit(Guid userId, string entityName);
}

public class PermissionService : IPermissionService
{
    private readonly HeraDbContext _context;

    public PermissionService(HeraDbContext context)
    {
        _context = context;
    }

    public async Task<bool> CanRead(Guid userId, string entityName)
        => await CheckPermission(userId, entityName, PermissionType.Read);

    public async Task<bool> CanWrite(Guid userId, string entityName)
        => await CheckPermission(userId, entityName, PermissionType.Write);

    public async Task<bool> CanCreate(Guid userId, string entityName)
        => await CheckPermission(userId, entityName, PermissionType.Create);

    public async Task<bool> CanDelete(Guid userId, string entityName)
        => await CheckPermission(userId, entityName, PermissionType.Delete);

    public async Task<bool> CanSubmit(Guid userId, string entityName)
        => await CheckPermission(userId, entityName, PermissionType.Submit);

    private async Task<bool> CheckPermission(Guid userId, string entityName, PermissionType permissionType)
    {
        // Get user's roles
        var userRoles = await _context.UserRoles
            .Where(ur => ur.UserId == userId)
            .Select(ur => ur.RoleId)
            .ToListAsync();

        if (userRoles.Count == 0)
            return false; // No roles = no permission

        // Get entity definition
        var entity = await _context.EntityDefinitions
            .FirstOrDefaultAsync(e => e.Name == entityName);

        if (entity == null)
            return false; // Entity doesn't exist

        // Check if ANY role has this permission (union across roles)
        var hasPermission = await _context.PermissionRules
            .Where(pr => userRoles.Contains(pr.RoleId))
            .Where(pr => pr.PermissionType == permissionType)
            .Where(pr => pr.EntityDefinitionId == null || pr.EntityDefinitionId == entity.Id)
            .AnyAsync();

        return hasPermission;
    }
}
