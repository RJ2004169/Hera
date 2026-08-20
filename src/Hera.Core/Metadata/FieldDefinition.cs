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

/// <summary>
/// A shape a text value must take, beyond its field type.
///
/// Email validation previously keyed off whether a field's *name* contained "email", which
/// is a guess dressed as a rule: it silently validates `contact_email` and silently does not
/// validate `primary_contact`. Declaring the format makes the intent explicit and gives the
/// server something to enforce rather than inferring from a naming convention.
/// </summary>
public enum FieldFormat
{
    None,
    Email,
    Url,
    Phone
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

    /// <summary>Extra shape required of a text value. Applies to Data and Text fields.</summary>
    public FieldFormat Format { get; set; } = FieldFormat.None;

    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; }

    public EntityDefinition EntityDefinition { get; set; } = null!;
}
