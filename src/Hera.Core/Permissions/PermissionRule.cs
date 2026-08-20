using Hera.Core.Auth;
using Hera.Core.Metadata;

namespace Hera.Core.Permissions;

public enum PermissionType
{
    Read,
    Write,
    Create,
    Delete,

    /// <summary>Move a draft into its submitted state.</summary>
    Submit,

    /// <summary>Withdraw a submitted document. Separate from Submit because approving
    /// something and revoking it are different authorities.</summary>
    Cancel,

    /// <summary>Copy a cancelled document into a fresh draft.</summary>
    Amend,

    /// <summary>
    /// Change what an entity *is* — its fields, layout, and rules — as opposed to changing
    /// records within it. Held against a specific entity to administer that one, or against
    /// all entities to create new ones.
    ///
    /// Deliberately separate from Write: someone who maintains invoices all day should not
    /// thereby be able to redefine what an invoice is.
    /// </summary>
    Administer
}

/// <summary>
/// A single grant. The model is grant-only and default-deny: nothing is permitted
/// unless some rule allows it, and there are no deny rules to reason about. A user's
/// access is the union of the grants their roles carry.
///
/// One shape covers all three levels:
///   entity-level  — <see cref="FieldDefinitionId"/> null, <see cref="ConditionExpression"/> null
///   field-level   — <see cref="FieldDefinitionId"/> set
///   row-level     — <see cref="ConditionExpression"/> set on an entity-level rule
/// </summary>
public class PermissionRule
{
    public Guid Id { get; set; }

    public Guid RoleId { get; set; }

    /// <summary>Null means the rule applies to every entity.</summary>
    public Guid? EntityDefinitionId { get; set; }

    /// <summary>
    /// Null means the rule is entity-level. When a role has any field-level rules for an
    /// entity and permission, that role's grant narrows to exactly those fields — field
    /// rules restrict, they never extend a grant the entity level did not already give.
    /// </summary>
    public Guid? FieldDefinitionId { get; set; }

    public PermissionType PermissionType { get; set; }

    /// <summary>
    /// A "simple" grammar expression limiting which rows the grant covers, compiled to a
    /// SQL WHERE predicate so filtering happens in the database rather than after fetching.
    /// Supports the context variable <c>current_user</c>. Null means all rows.
    /// Only meaningful on entity-level rules.
    /// </summary>
    public string? ConditionExpression { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }

    public Role Role { get; set; } = null!;
    public FieldDefinition? FieldDefinition { get; set; }
}
