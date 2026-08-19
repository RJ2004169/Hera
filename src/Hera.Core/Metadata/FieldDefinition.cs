namespace Hera.Core.Metadata;

public enum FieldType
{
    Data,
    Text,
    Int,
    Float,
    Currency,
    Date,
    DateTime,
    Select,
    Link,
    Table,
    Check,
    Attach,
    Json,
    Code
}

public enum StorageMode
{
    Column,
    JsonbKey
}

public class FieldDefinition
{
    public Guid Id { get; set; }
    public Guid EntityDefinitionId { get; set; }
    public string FieldName { get; set; } = null!;
    public string Label { get; set; } = null!;
    public FieldType FieldType { get; set; }
    public string? Options { get; set; }
    public StorageMode StorageMode { get; set; } = StorageMode.JsonbKey;
    public bool IsRequired { get; set; }
    public bool IsUnique { get; set; }
    public bool IsReadOnly { get; set; }
    public string? DefaultValue { get; set; }
    public string? DependsOn { get; set; }
    public string? ValidationExpression { get; set; }
    public bool InListView { get; set; }
    public bool InStandardFilter { get; set; }
    public int? Precision { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; }

    public EntityDefinition EntityDefinition { get; set; } = null!;
}
