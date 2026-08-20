using System.Text.RegularExpressions;
using Hera.Core.Metadata;
using Microsoft.EntityFrameworkCore;

namespace Hera.Infrastructure.Services;

public record MetadataResult(bool Success, string? Error = null, object? Value = null)
{
    public static MetadataResult Failed(string error) => new(false, error);
    public static MetadataResult Ok(object? value = null) => new(true, Value: value);
}

/// <summary>
/// Creates and edits the metadata that defines entities — the write side of the low-code
/// layer, which until now only a seed script could reach.
///
/// Two rules shape everything here:
///
/// **Names reach DDL.** An entity's name becomes a table name and a field's name becomes a
/// column name. Both are validated against a strict pattern before going anywhere near SQL,
/// because unlike query parameters there is no bound-parameter equivalent for an identifier.
///
/// **Fields added to an existing entity are JSONB.** Per the storage strategy: user-created
/// fields start in <c>custom_data</c>, which needs no DDL and cannot fail halfway. Promoting
/// one to a real column is a separate, deliberate operation — not something an admin screen
/// does casually, because that is the change that needs a reviewable migration.
/// </summary>
public class MetadataService
{
    /// <summary>
    /// Lowercase, starts with a letter, no spaces or punctuation. Deliberately narrower than
    /// Postgres allows: these become identifiers, and the safest identifier is a boring one.
    /// </summary>
    private static readonly Regex ValidName = new("^[a-z][a-z0-9_]{0,62}$", RegexOptions.Compiled);

    /// <summary>
    /// Names that would collide with the system columns every generated table carries.
    /// </summary>
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "created_at", "modified_at", "workflow_state", "amended_from",
        "parent_id", "idx", "custom_data"
    };

    private readonly HeraDbContext _context;
    private readonly TableGenerationService _tables;
    private readonly FormLayoutService _layouts;
    private readonly WorkflowService _workflow;

    public MetadataService(
        HeraDbContext context,
        TableGenerationService tables,
        FormLayoutService layouts,
        WorkflowService workflow)
    {
        _context = context;
        _tables = tables;
        _layouts = layouts;
        _workflow = workflow;
    }

    public static string? ValidateName(string? name, string what)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return $"{what} is required.";
        }

        if (!ValidName.IsMatch(name))
        {
            return $"{what} must be lowercase letters, digits, and underscores, starting with a letter.";
        }

        if (ReservedNames.Contains(name))
        {
            return $"'{name}' is reserved by the system.";
        }

        return null;
    }

    /// <summary>
    /// Creates an entity, its physical table, a default form layout, and — when submittable —
    /// its lifecycle, so it is immediately usable.
    ///
    /// The table is created inside the request rather than queued. At this scale a CREATE
    /// TABLE is quick, and "define an entity and immediately get a working form" is the whole
    /// promise; a pending state the user has to poll would undercut it. The seam to move this
    /// to a background job later is this method.
    /// </summary>
    public async Task<MetadataResult> CreateEntityAsync(
        string name,
        string label,
        Guid moduleId,
        bool isSubmittable,
        bool isChildTable,
        bool isTree = false,
        string? displayField = null)
    {
        var nameError = ValidateName(name, "Entity name");
        if (nameError != null) return MetadataResult.Failed(nameError);

        if (string.IsNullOrWhiteSpace(label))
        {
            return MetadataResult.Failed("Label is required.");
        }

        if (await _context.EntityDefinitions.AnyAsync(e => e.Name == name))
        {
            return MetadataResult.Failed($"An entity named '{name}' already exists.");
        }

        if (!await _context.Modules.AnyAsync(m => m.Id == moduleId))
        {
            return MetadataResult.Failed("Module not found.");
        }

        var entity = new EntityDefinition
        {
            Id = Guid.NewGuid(),
            Name = name,
            Label = label,
            ModuleId = moduleId,
            TableName = $"ent_{name}",
            IsCustom = true,
            IsSubmittable = isSubmittable,
            IsChildTable = isChildTable,
            IsTree = isTree,
            DisplayField = displayField,
            Version = 1,
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow
        };

        // The whole set-up is one unit: an entity row with no table behind it would be a
        // definition of something that cannot hold data.
        await using var transaction = await _context.Database.BeginTransactionAsync();

        _context.EntityDefinitions.Add(entity);
        await _context.SaveChangesAsync();

        await _tables.CreateTableAsync(entity);
        await _layouts.CreateDefaultLayoutAsync(entity);
        await _workflow.CreateDefaultWorkflowAsync(entity);

        await transaction.CommitAsync();

        return MetadataResult.Ok(new { entity.Id, entity.Name, entity.Label, entity.TableName });
    }

    /// <summary>
    /// Names which field identifies a record when it is referenced from elsewhere.
    /// Validated against the entity's fields, because a name that does not resolve would
    /// silently fall back to guessing — the exact behaviour this exists to replace.
    /// </summary>
    public async Task<MetadataResult> SetDisplayFieldAsync(EntityDefinition entity, string? fieldName)
    {
        if (fieldName != null)
        {
            var exists = await _context.FieldDefinitions
                .AnyAsync(f => f.EntityDefinitionId == entity.Id && f.FieldName == fieldName);

            if (!exists)
            {
                return MetadataResult.Failed($"'{entity.Name}' has no field named '{fieldName}'.");
            }
        }

        var tracked = await _context.EntityDefinitions.FirstAsync(e => e.Id == entity.Id);
        tracked.DisplayField = fieldName;
        tracked.Version += 1;
        tracked.ModifiedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return MetadataResult.Ok(new { entity = entity.Name, displayField = fieldName });
    }

    /// <summary>
    /// Adds a field to an existing entity. Always JSONB-backed — see the class comment.
    /// </summary>
    public async Task<MetadataResult> AddFieldAsync(
        EntityDefinition entity,
        string fieldName,
        string label,
        FieldType fieldType,
        bool isRequired,
        bool inListView,
        string? options,
        string? validationExpression,
        string? dependsOn,
        FieldFormat format = FieldFormat.None,
        bool isUnique = false)
    {
        var nameError = ValidateName(fieldName, "Field name");
        if (nameError != null) return MetadataResult.Failed(nameError);

        if (string.IsNullOrWhiteSpace(label))
        {
            return MetadataResult.Failed("Label is required.");
        }

        if (await _context.FieldDefinitions
                .AnyAsync(f => f.EntityDefinitionId == entity.Id && f.FieldName == fieldName))
        {
            return MetadataResult.Failed($"'{entity.Name}' already has a field named '{fieldName}'.");
        }

        if (fieldType is FieldType.Link or FieldType.Table)
        {
            if (string.IsNullOrWhiteSpace(options))
            {
                return MetadataResult.Failed(
                    $"A {fieldType} field must name the entity it points at.");
            }

            if (!await _context.EntityDefinitions.AnyAsync(e => e.Name == options))
            {
                return MetadataResult.Failed($"No entity named '{options}'.");
            }
        }

        var ruleError = ValidateExpression(validationExpression, "Validation")
                        ?? ValidateExpression(dependsOn, "Depends-on");
        if (ruleError != null) return MetadataResult.Failed(ruleError);

        var nextSortOrder = await _context.FieldDefinitions
            .Where(f => f.EntityDefinitionId == entity.Id)
            .Select(f => (int?)f.SortOrder)
            .MaxAsync() ?? 0;

        var field = new FieldDefinition
        {
            Id = Guid.NewGuid(),
            EntityDefinitionId = entity.Id,
            FieldName = fieldName,
            Label = label,
            FieldType = fieldType,
            // Not a choice the caller gets to make: JSONB needs no DDL, so adding a field
            // can never half-succeed against the physical table.
            StorageMode = fieldType == FieldType.Table ? StorageMode.Column : StorageMode.JsonbKey,
            IsRequired = isRequired,
            IsUnique = isUnique,
            InListView = inListView,
            Options = options,
            Format = format,
            // Note: for a JSONB-backed field this is enforced by RecordValidator rather than
            // a database constraint, since only real columns can carry UNIQUE. That is the
            // trade for being able to add a field without a migration.
            ValidationExpression = validationExpression,
            DependsOn = dependsOn,
            SortOrder = nextSortOrder + 1,
            CreatedAt = DateTime.UtcNow
        };

        _context.FieldDefinitions.Add(field);
        await BumpEntityVersionAsync(entity);
        await _context.SaveChangesAsync();

        // A field that is not placed on the form exists but never renders.
        await _layouts.AddFieldToDefaultLayoutAsync(entity.Id, field.Id);

        return MetadataResult.Ok(new
        {
            field.Id,
            field.FieldName,
            field.Label,
            storageMode = field.StorageMode.ToString()
        });
    }

    /// <summary>
    /// Edits a field's presentation and rules. Its name, type, and storage are fixed once
    /// created: changing any of them would mean rewriting data that already exists, which is
    /// the migration path this deliberately does not offer from an admin screen.
    /// </summary>
    public async Task<MetadataResult> UpdateFieldAsync(
        EntityDefinition entity,
        string fieldName,
        string? label,
        bool? isRequired,
        bool? inListView,
        string? validationExpression,
        string? dependsOn,
        FieldFormat? format = null)
    {
        var field = await _context.FieldDefinitions
            .FirstOrDefaultAsync(f => f.EntityDefinitionId == entity.Id && f.FieldName == fieldName);

        if (field == null)
        {
            return MetadataResult.Failed($"'{entity.Name}' has no field named '{fieldName}'.");
        }

        var ruleError = ValidateExpression(validationExpression, "Validation")
                        ?? ValidateExpression(dependsOn, "Depends-on");
        if (ruleError != null) return MetadataResult.Failed(ruleError);

        if (label != null) field.Label = label;
        if (format.HasValue) field.Format = format.Value;
        if (isRequired.HasValue) field.IsRequired = isRequired.Value;
        if (inListView.HasValue) field.InListView = inListView.Value;

        // An empty string clears a rule; null leaves it alone.
        if (validationExpression != null)
            field.ValidationExpression = validationExpression.Length == 0 ? null : validationExpression;
        if (dependsOn != null)
            field.DependsOn = dependsOn.Length == 0 ? null : dependsOn;

        await BumpEntityVersionAsync(entity);
        await _context.SaveChangesAsync();

        return MetadataResult.Ok(new { field.FieldName, field.Label });
    }

    /// <summary>
    /// Removes a field's definition. The data it held stays in <c>custom_data</c> rather than
    /// being deleted — dropping a field should not silently destroy what people entered, and
    /// re-adding the field brings it back. Purging is a separate, explicit operation.
    /// </summary>
    public async Task<MetadataResult> RemoveFieldAsync(EntityDefinition entity, string fieldName)
    {
        var field = await _context.FieldDefinitions
            .FirstOrDefaultAsync(f => f.EntityDefinitionId == entity.Id && f.FieldName == fieldName);

        if (field == null)
        {
            return MetadataResult.Failed($"'{entity.Name}' has no field named '{fieldName}'.");
        }

        if (field.StorageMode == StorageMode.Column)
        {
            return MetadataResult.Failed(
                $"'{fieldName}' is stored as a real column. Dropping it needs a reviewed " +
                "migration rather than an edit here.");
        }

        // Remove it from any layout first, or the layout would point at nothing.
        var placements = await _context.FormSectionFields
            .Where(sf => sf.FieldDefinitionId == field.Id)
            .ToListAsync();
        _context.FormSectionFields.RemoveRange(placements);

        _context.FieldDefinitions.Remove(field);
        await BumpEntityVersionAsync(entity);
        await _context.SaveChangesAsync();

        return MetadataResult.Ok(new { removed = fieldName, dataRetained = true });
    }

    /// <summary>
    /// Clients cache a schema against its version, so anything that changes the shape of an
    /// entity has to move it. Forgetting would leave every client on a stale schema
    /// indefinitely, with no error to notice.
    /// </summary>
    private Task BumpEntityVersionAsync(EntityDefinition entity)
    {
        var tracked = _context.EntityDefinitions.Local.FirstOrDefault(e => e.Id == entity.Id)
                      ?? entity;

        if (_context.Entry(tracked).State == EntityState.Detached)
        {
            _context.EntityDefinitions.Attach(tracked);
        }

        tracked.Version += 1;
        tracked.ModifiedAt = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Rejects a rule that does not parse, at the point it is authored. A rule stored broken
    /// would fail silently later — the client would skip it and the server would report an
    /// unhelpful error against a record that was fine.
    /// </summary>
    private static string? ValidateExpression(string? expression, string what)
    {
        if (string.IsNullOrWhiteSpace(expression)) return null;

        try
        {
            new Core.Expressions.ExpressionParser(expression).Parse();
            return null;
        }
        catch (Exception ex)
        {
            return $"{what} rule is not valid: {ex.Message}";
        }
    }
}
