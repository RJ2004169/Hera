namespace Hera.Core.Metadata;

public class Module
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public string Label { get; set; } = null!;
    public string? Icon { get; set; }
    public int SortOrder { get; set; }

    public ICollection<EntityDefinition> Entities { get; set; } = new List<EntityDefinition>();
}
