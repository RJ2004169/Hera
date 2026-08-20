using Hera.Core.Auth;

namespace Hera.Core.Permissions;

public enum PermissionType
{
    Read,
    Write,
    Create,
    Delete,
    Submit
}

public enum GrantLevel
{
    None,    // No access
    Own,     // Only own records (for row-level later)
    All      // All records
}

public class PermissionRule
{
    public Guid Id { get; set; }
    public Guid RoleId { get; set; }
    public Guid? EntityDefinitionId { get; set; } // null = all entities
    public PermissionType PermissionType { get; set; }
    public GrantLevel GrantLevel { get; set; } = GrantLevel.All;
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }

    // Navigation properties
    public Role Role { get; set; } = null!;
}
