namespace Hera.Core.Metadata;

public enum ViewType
{
    Form,
    QuickEntry,
    Mobile
}

public class FormLayout
{
    public Guid Id { get; set; }
    public Guid EntityDefinitionId { get; set; }
    public ViewType ViewType { get; set; }
    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }

    public EntityDefinition EntityDefinition { get; set; } = null!;
    public List<FormSection> Sections { get; set; } = new();
}

public class FormSection
{
    public Guid Id { get; set; }
    public Guid FormLayoutId { get; set; }
    public string Label { get; set; } = string.Empty;
    public int ColumnCount { get; set; } = 1;
    public bool Collapsed { get; set; } = false;
    public int SortOrder { get; set; }

    public FormLayout FormLayout { get; set; } = null!;
    public List<FormSectionField> Fields { get; set; } = new();
}

public class FormSectionField
{
    public Guid Id { get; set; }
    public Guid FormSectionId { get; set; }
    public Guid FieldDefinitionId { get; set; }
    public int ColumnSpan { get; set; } = 1;
    public string? Widget { get; set; }
    public int SortOrder { get; set; }

    public FormSection FormSection { get; set; } = null!;
    public FieldDefinition FieldDefinition { get; set; } = null!;
}
