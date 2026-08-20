namespace Hera.Core.Metadata;

public class EntityDefinition
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public string Label { get; set; } = null!;
    public Guid ModuleId { get; set; }
    public string TableName { get; set; } = null!;
    public bool IsCustom { get; set; }
    public bool IsChildTable { get; set; }
    public bool IsSubmittable { get; set; }

    /// <summary>
    /// Records form a hierarchy through <c>parent_id</c>, pointing at another row in this
    /// same table. A Chart of Accounts is the archetype: groups contain groups contain
    /// ledgers, and only the leaves hold money.
    ///
    /// Stored as an adjacency list rather than a materialized path. A path column makes
    /// subtree reads a prefix match, but every move rewrites the path of every descendant —
    /// and a half-finished rewrite silently detaches accounts from their parent. Charts are
    /// shallow enough that a recursive query is cheap, and correctness under reorganisation
    /// matters more than shaving a join.
    /// </summary>
    public bool IsTree { get; set; }

    /// <summary>
    /// The field to show when a record of this entity is referenced from elsewhere.
    ///
    /// Without it a Link picker has to guess — it used the first text-ish field it found,
    /// which is right often enough to hide that it is a guess and wrong exactly when a
    /// record's identity lives somewhere else. Null falls back to that guess.
    /// </summary>
    public string? DisplayField { get; set; }
    public bool TrackChanges { get; set; }
    public string? NamingRule { get; set; }
    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }

    public Module Module { get; set; } = null!;
    public ICollection<FieldDefinition> Fields { get; set; } = new List<FieldDefinition>();
}
