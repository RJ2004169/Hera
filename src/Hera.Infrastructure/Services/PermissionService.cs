using Hera.Core.Expressions;
using Hera.Core.Metadata;
using Hera.Core.Permissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Hera.Infrastructure.Services;

/// <summary>
/// What a user may do with one entity, resolved once and cached.
/// </summary>
public class EntityAccess
{
    /// <summary>Permissions granted at the entity level.</summary>
    public HashSet<PermissionType> Permissions { get; init; } = new();

    /// <summary>
    /// Field names reachable per permission. A permission absent from this map means
    /// no field restriction applies — every field is covered by the entity-level grant.
    /// </summary>
    public Dictionary<PermissionType, HashSet<string>> FieldGrants { get; init; } = new();

    /// <summary>
    /// Row conditions per permission, one per contributing role. An empty list means
    /// unrestricted. They combine with OR, since access is the union of role grants.
    /// </summary>
    public Dictionary<PermissionType, List<string>> RowConditions { get; init; } = new();

    public bool Allows(PermissionType permission) => Permissions.Contains(permission);

    /// <summary>
    /// Null means "no field restriction". Otherwise, only the returned names are allowed.
    /// </summary>
    public IReadOnlySet<string>? AllowedFields(PermissionType permission)
        => FieldGrants.TryGetValue(permission, out var fields) ? fields : null;

    public IReadOnlyList<string> ConditionsFor(PermissionType permission)
        => RowConditions.TryGetValue(permission, out var conditions) ? conditions : Array.Empty<string>();
}

public interface IPermissionService
{
    Task<bool> CanRead(Guid userId, string entityName);
    Task<bool> CanWrite(Guid userId, string entityName);
    Task<bool> CanCreate(Guid userId, string entityName);
    Task<bool> CanDelete(Guid userId, string entityName);
    Task<bool> CanSubmit(Guid userId, string entityName);

    Task<EntityAccess> GetAccessAsync(Guid userId, string entityName);

    /// <summary>
    /// Compiles the user's row conditions into a SQL predicate, or null when unrestricted.
    /// Appends its bound values to <paramref name="parameters"/>.
    /// </summary>
    (string? Sql, bool Unrestricted) BuildRowPredicate(
        EntityAccess access,
        PermissionType permission,
        Guid userId,
        IEnumerable<FieldDefinition> fields,
        Dictionary<string, object> parameters);
}

public class PermissionService : IPermissionService
{
    private static readonly TimeSpan AccessCacheTtl = TimeSpan.FromMinutes(5);

    private readonly HeraDbContext _context;
    private readonly IMemoryCache _cache;
    private readonly ISecurityVersionProvider _securityVersion;

    public PermissionService(
        HeraDbContext context,
        IMemoryCache cache,
        ISecurityVersionProvider securityVersion)
    {
        _context = context;
        _cache = cache;
        _securityVersion = securityVersion;
    }

    public Task<bool> CanRead(Guid userId, string entityName) => Allows(userId, entityName, PermissionType.Read);
    public Task<bool> CanWrite(Guid userId, string entityName) => Allows(userId, entityName, PermissionType.Write);
    public Task<bool> CanCreate(Guid userId, string entityName) => Allows(userId, entityName, PermissionType.Create);
    public Task<bool> CanDelete(Guid userId, string entityName) => Allows(userId, entityName, PermissionType.Delete);
    public Task<bool> CanSubmit(Guid userId, string entityName) => Allows(userId, entityName, PermissionType.Submit);

    private async Task<bool> Allows(Guid userId, string entityName, PermissionType permission)
        => (await GetAccessAsync(userId, entityName)).Allows(permission);

    public async Task<EntityAccess> GetAccessAsync(Guid userId, string entityName)
    {
        var version = await _securityVersion.GetAsync();
        var key = $"access:{userId}:{entityName}:v{version}";

        if (_cache.TryGetValue(key, out EntityAccess? cached) && cached is not null)
        {
            return cached;
        }

        var access = await ResolveAccessAsync(userId, entityName);
        _cache.Set(key, access, AccessCacheTtl);
        return access;
    }

    private async Task<EntityAccess> ResolveAccessAsync(Guid userId, string entityName)
    {
        var access = new EntityAccess();

        var roleIds = await _context.UserRoles
            .Where(ur => ur.UserId == userId)
            .Select(ur => ur.RoleId)
            .ToListAsync();

        if (roleIds.Count == 0)
        {
            return access;
        }

        var entity = await _context.EntityDefinitions
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Name == entityName);

        if (entity == null)
        {
            return access;
        }

        var rules = await _context.PermissionRules
            .AsNoTracking()
            .Include(r => r.FieldDefinition)
            .Where(r => roleIds.Contains(r.RoleId))
            .Where(r => r.EntityDefinitionId == null || r.EntityDefinitionId == entity.Id)
            .ToListAsync();

        foreach (var permission in Enum.GetValues<PermissionType>())
        {
            var forPermission = rules.Where(r => r.PermissionType == permission).ToList();

            // Only roles holding the entity-level grant can contribute anything.
            var grantingRoles = forPermission
                .Where(r => r.FieldDefinitionId == null)
                .Select(r => r.RoleId)
                .ToHashSet();

            if (grantingRoles.Count == 0)
            {
                continue;
            }

            access.Permissions.Add(permission);

            ResolveFieldGrants(access, permission, forPermission, grantingRoles);
            ResolveRowConditions(access, permission, forPermission, grantingRoles);
        }

        return access;
    }

    /// <summary>
    /// A role that declares field rules is narrowed to exactly those fields. A role that
    /// declares none keeps the full entity-level grant — and because grants union, one
    /// such role makes the restriction moot for this user.
    /// </summary>
    private static void ResolveFieldGrants(
        EntityAccess access,
        PermissionType permission,
        List<PermissionRule> forPermission,
        HashSet<Guid> grantingRoles)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var roleId in grantingRoles)
        {
            var fieldRules = forPermission
                .Where(r => r.RoleId == roleId && r.FieldDefinitionId != null && r.FieldDefinition != null)
                .ToList();

            if (fieldRules.Count == 0)
            {
                // This role is unrestricted, so the user is unrestricted.
                return;
            }

            foreach (var rule in fieldRules)
            {
                allowed.Add(rule.FieldDefinition!.FieldName);
            }
        }

        access.FieldGrants[permission] = allowed;
    }

    /// <summary>
    /// Conditions combine with OR. A contributing role without a condition sees every row,
    /// which likewise makes the whole permission unrestricted.
    /// </summary>
    private static void ResolveRowConditions(
        EntityAccess access,
        PermissionType permission,
        List<PermissionRule> forPermission,
        HashSet<Guid> grantingRoles)
    {
        var conditions = new List<string>();

        foreach (var roleId in grantingRoles)
        {
            var entityRules = forPermission
                .Where(r => r.RoleId == roleId && r.FieldDefinitionId == null)
                .ToList();

            if (entityRules.Any(r => string.IsNullOrWhiteSpace(r.ConditionExpression)))
            {
                return;
            }

            conditions.AddRange(entityRules.Select(r => r.ConditionExpression!));
        }

        if (conditions.Count > 0)
        {
            access.RowConditions[permission] = conditions;
        }
    }

    public (string? Sql, bool Unrestricted) BuildRowPredicate(
        EntityAccess access,
        PermissionType permission,
        Guid userId,
        IEnumerable<FieldDefinition> fields,
        Dictionary<string, object> parameters)
    {
        var conditions = access.ConditionsFor(permission);
        if (conditions.Count == 0)
        {
            return (null, true);
        }

        var context = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["current_user"] = userId
        };

        var fieldList = fields.ToList();
        var compiled = new List<string>();

        for (var i = 0; i < conditions.Count; i++)
        {
            var compiler = new ExpressionSqlCompiler(fieldList, parameters, $"perm{i}_", context);
            compiled.Add(compiler.Compile(new ExpressionParser(conditions[i]).Parse()));
        }

        return ($"({string.Join(" OR ", compiled)})", false);
    }
}
