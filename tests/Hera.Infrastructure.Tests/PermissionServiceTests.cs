using Hera.Core.Auth;
using Hera.Core.Metadata;
using Hera.Core.Permissions;
using Hera.Infrastructure;
using Hera.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Hera.Infrastructure.Tests;

/// <summary>
/// Covers how grants combine. The rules are easy to state and easy to get subtly wrong:
/// grants union across roles, field rules narrow the role that declares them, and a role
/// with no restriction makes the restriction moot for that user.
/// </summary>
public class PermissionServiceTests : IDisposable
{
    private readonly HeraDbContext _context;
    private readonly PermissionService _service;

    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _roleA = Guid.NewGuid();
    private readonly Guid _roleB = Guid.NewGuid();
    private readonly Guid _entityId = Guid.NewGuid();
    private readonly FieldDefinition _name;
    private readonly FieldDefinition _salary;

    public PermissionServiceTests()
    {
        var options = new DbContextOptionsBuilder<HeraDbContext>()
            .UseInMemoryDatabase($"perm-{Guid.NewGuid()}")
            .Options;
        _context = new HeraDbContext(options);

        _context.EntityDefinitions.Add(new EntityDefinition
        {
            Id = _entityId, Name = "employee", Label = "Employee",
            TableName = "ent_employee", ModuleId = Guid.NewGuid()
        });

        _name = new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = _entityId,
            FieldName = "name", Label = "Name",
            FieldType = FieldType.Text, StorageMode = StorageMode.Column
        };
        _salary = new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = _entityId,
            FieldName = "salary", Label = "Salary",
            FieldType = FieldType.Currency, StorageMode = StorageMode.Column
        };
        _context.FieldDefinitions.AddRange(_name, _salary);
        _context.SaveChanges();

        var cache = new MemoryCache(new MemoryCacheOptions());
        _service = new PermissionService(_context, cache, new StubSecurityVersion());
    }

    public void Dispose() => _context.Dispose();

    private void GrantRole(Guid roleId) =>
        _context.UserRoles.Add(new UserRole { UserId = _userId, RoleId = roleId });

    private void AddRule(
        Guid roleId,
        PermissionType permission,
        Guid? fieldId = null,
        string? condition = null,
        bool allEntities = false)
    {
        _context.PermissionRules.Add(new PermissionRule
        {
            Id = Guid.NewGuid(),
            RoleId = roleId,
            EntityDefinitionId = allEntities ? null : _entityId,
            FieldDefinitionId = fieldId,
            PermissionType = permission,
            ConditionExpression = condition
        });
    }

    private Task<EntityAccess> Access()
    {
        _context.SaveChanges();
        return _service.GetAccessAsync(_userId, "employee");
    }

    [Fact]
    public async Task No_roles_grants_nothing()
    {
        var access = await Access();

        Assert.False(access.Allows(PermissionType.Read));
    }

    [Fact]
    public async Task Entity_level_grant_is_honoured()
    {
        GrantRole(_roleA);
        AddRule(_roleA, PermissionType.Read);

        var access = await Access();

        Assert.True(access.Allows(PermissionType.Read));
        Assert.False(access.Allows(PermissionType.Delete));
    }

    [Fact]
    public async Task Rule_covering_all_entities_applies_to_this_one()
    {
        GrantRole(_roleA);
        AddRule(_roleA, PermissionType.Read, allEntities: true);

        Assert.True((await Access()).Allows(PermissionType.Read));
    }

    [Fact]
    public async Task Permissions_union_across_roles()
    {
        GrantRole(_roleA);
        GrantRole(_roleB);
        AddRule(_roleA, PermissionType.Read);
        AddRule(_roleB, PermissionType.Delete);

        var access = await Access();

        Assert.True(access.Allows(PermissionType.Read));
        Assert.True(access.Allows(PermissionType.Delete));
    }

    [Fact]
    public async Task Field_rules_without_an_entity_level_grant_grant_nothing()
    {
        // Field rules narrow an existing grant; they never create one.
        GrantRole(_roleA);
        AddRule(_roleA, PermissionType.Read, fieldId: _name.Id);

        Assert.False((await Access()).Allows(PermissionType.Read));
    }

    [Fact]
    public async Task No_field_rules_means_no_field_restriction()
    {
        GrantRole(_roleA);
        AddRule(_roleA, PermissionType.Read);

        Assert.Null((await Access()).AllowedFields(PermissionType.Read));
    }

    [Fact]
    public async Task Field_rules_narrow_the_role_that_declares_them()
    {
        GrantRole(_roleA);
        AddRule(_roleA, PermissionType.Read);
        AddRule(_roleA, PermissionType.Read, fieldId: _name.Id);

        var allowed = (await Access()).AllowedFields(PermissionType.Read);

        Assert.NotNull(allowed);
        Assert.Contains("name", allowed!);
        Assert.DoesNotContain("salary", allowed!);
    }

    [Fact]
    public async Task An_unrestricted_role_lifts_another_roles_field_restriction()
    {
        // Grants union, so holding one unrestricted role means the user is unrestricted.
        GrantRole(_roleA);
        GrantRole(_roleB);
        AddRule(_roleA, PermissionType.Read);
        AddRule(_roleA, PermissionType.Read, fieldId: _name.Id);
        AddRule(_roleB, PermissionType.Read);

        Assert.Null((await Access()).AllowedFields(PermissionType.Read));
    }

    [Fact]
    public async Task Field_grants_from_two_restricted_roles_combine()
    {
        GrantRole(_roleA);
        GrantRole(_roleB);
        AddRule(_roleA, PermissionType.Read);
        AddRule(_roleA, PermissionType.Read, fieldId: _name.Id);
        AddRule(_roleB, PermissionType.Read);
        AddRule(_roleB, PermissionType.Read, fieldId: _salary.Id);

        var allowed = (await Access()).AllowedFields(PermissionType.Read);

        Assert.NotNull(allowed);
        Assert.Contains("name", allowed!);
        Assert.Contains("salary", allowed!);
    }

    [Fact]
    public async Task Row_condition_is_captured()
    {
        GrantRole(_roleA);
        AddRule(_roleA, PermissionType.Read, condition: "name == 'Jane'");

        Assert.Single((await Access()).ConditionsFor(PermissionType.Read));
    }

    [Fact]
    public async Task A_role_without_a_condition_lifts_another_roles_condition()
    {
        GrantRole(_roleA);
        GrantRole(_roleB);
        AddRule(_roleA, PermissionType.Read, condition: "name == 'Jane'");
        AddRule(_roleB, PermissionType.Read);

        Assert.Empty((await Access()).ConditionsFor(PermissionType.Read));
    }

    [Fact]
    public async Task Row_conditions_compile_to_an_or_of_both_conditions()
    {
        GrantRole(_roleA);
        GrantRole(_roleB);
        AddRule(_roleA, PermissionType.Read, condition: "name == 'Jane'");
        AddRule(_roleB, PermissionType.Read, condition: "name == 'John'");

        var access = await Access();
        var parameters = new Dictionary<string, object>();
        var (sql, unrestricted) = _service.BuildRowPredicate(
            access, PermissionType.Read, _userId, new[] { _name, _salary }, parameters);

        Assert.False(unrestricted);
        Assert.Contains(" OR ", sql!);
        Assert.Equal(2, parameters.Count);
        Assert.DoesNotContain("Jane", sql!);
    }

    [Fact]
    public async Task No_conditions_compiles_to_unrestricted()
    {
        GrantRole(_roleA);
        AddRule(_roleA, PermissionType.Read);

        var (sql, unrestricted) = _service.BuildRowPredicate(
            await Access(), PermissionType.Read, _userId, new[] { _name }, new Dictionary<string, object>());

        Assert.True(unrestricted);
        Assert.Null(sql);
    }

    [Fact]
    public async Task Current_user_in_a_condition_binds_the_caller_id()
    {
        GrantRole(_roleA);
        AddRule(_roleA, PermissionType.Read, condition: "name == current_user");

        var parameters = new Dictionary<string, object>();
        _service.BuildRowPredicate(
            await Access(), PermissionType.Read, _userId, new[] { _name }, parameters);

        Assert.Contains(_userId, parameters.Values);
    }

    private class StubSecurityVersion : ISecurityVersionProvider
    {
        public Task<long> GetAsync() => Task.FromResult(1L);
        public Task BumpAsync() => Task.CompletedTask;
    }
}
