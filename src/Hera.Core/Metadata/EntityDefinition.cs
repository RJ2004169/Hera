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
    public bool IsTree { get; set; }
    public bool TrackChanges { get; set; }
    public string? NamingRule { get; set; }
    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }

    public Module Module { get; set; } = null!;
    public ICollection<FieldDefinition> Fields { get; set; } = new List<FieldDefinition>();
}
