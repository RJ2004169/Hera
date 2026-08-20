using System.Data.Common;
using Hera.Core.Metadata;
using Hera.Core.Permissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hera.Infrastructure.Services;

/// <summary>The outcome of attempting a transition.</summary>
public record TransitionResult(
    bool Success,
    string? Error = null,
    string? NewState = null,
    Guid? NewRecordId = null)
{
    public static TransitionResult Failed(string error) => new(false, error);
    public static TransitionResult Moved(string state) => new(true, NewState: state);
    public static TransitionResult Amended(Guid newRecordId) => new(true, NewRecordId: newRecordId);
}

/// <summary>
/// The document lifecycle: which state a record is in, what may be done to it there, and
/// what moving between states means.
/// </summary>
public class WorkflowService
{
    public const string DraftState = "Draft";
    public const string SubmittedState = "Submitted";
    public const string CancelledState = "Cancelled";

    private readonly HeraDbContext _context;
    private readonly ChildTableService _childTables;
    private readonly RecordValidator _validator;

    public WorkflowService(
        HeraDbContext context,
        ChildTableService childTables,
        RecordValidator validator)
    {
        _context = context;
        _childTables = childTables;
        _validator = validator;
    }

    /// <summary>
    /// Creates the Draft/Submitted/Cancelled lifecycle for a submittable entity, so a new
    /// entity is usable without anyone authoring states by hand — the same reasoning as the
    /// default form layout.
    /// </summary>
    public async Task CreateDefaultWorkflowAsync(EntityDefinition entity)
    {
        if (!entity.IsSubmittable) return;

        var draft = NewState(entity.Id, DraftState, isInitial: true, allowsEdit: true, order: 1);
        var submitted = NewState(entity.Id, SubmittedState, isInitial: false, allowsEdit: false, order: 2);
        var cancelled = NewState(entity.Id, CancelledState, isInitial: false, allowsEdit: false, order: 3);
        cancelled.IsFinal = true;

        _context.WorkflowStates.AddRange(draft, submitted, cancelled);
        await _context.SaveChangesAsync();

        _context.WorkflowTransitions.AddRange(
            new WorkflowTransition
            {
                Id = Guid.NewGuid(), EntityDefinitionId = entity.Id, Action = "submit",
                FromStateId = draft.Id, ToStateId = submitted.Id,
                RequiredPermission = PermissionType.Submit
            },
            new WorkflowTransition
            {
                Id = Guid.NewGuid(), EntityDefinitionId = entity.Id, Action = "cancel",
                FromStateId = submitted.Id, ToStateId = cancelled.Id,
                RequiredPermission = PermissionType.Cancel
            },
            new WorkflowTransition
            {
                Id = Guid.NewGuid(), EntityDefinitionId = entity.Id, Action = "amend",
                FromStateId = cancelled.Id, ToStateId = null,
                RequiredPermission = PermissionType.Amend,
                CreatesAmendment = true
            });

        await _context.SaveChangesAsync();
    }

    private static WorkflowState NewState(
        Guid entityId, string name, bool isInitial, bool allowsEdit, int order) => new()
    {
        Id = Guid.NewGuid(),
        EntityDefinitionId = entityId,
        Name = name,
        IsInitial = isInitial,
        AllowsEdit = allowsEdit,
        SortOrder = order
    };

    public async Task<List<WorkflowState>> GetStatesAsync(Guid entityId) =>
        await _context.WorkflowStates
            .AsNoTracking()
            .Where(s => s.EntityDefinitionId == entityId)
            .OrderBy(s => s.SortOrder)
            .ToListAsync();

    /// <summary>
    /// Whether a record in this state may be edited or deleted.
    ///
    /// An entity with no workflow is always editable — the lifecycle is opt-in, and a plain
    /// entity like Contact should not gain restrictions it never asked for.
    /// </summary>
    public async Task<bool> AllowsEditAsync(EntityDefinition entity, string? currentState)
    {
        if (!entity.IsSubmittable) return true;

        var states = await GetStatesAsync(entity.Id);
        if (states.Count == 0) return true;

        var state = states.FirstOrDefault(s => s.Name == (currentState ?? DraftState));

        // An unrecognised state is treated as locked. Failing closed is the safer default
        // when the lifecycle and the stored value have somehow diverged.
        return state?.AllowsEdit ?? false;
    }

    /// <summary>
    /// The transitions available from a record's current state, before permissions are
    /// considered. The caller filters by what the user may actually do.
    /// </summary>
    public async Task<List<WorkflowTransition>> GetAvailableTransitionsAsync(
        Guid entityId,
        string? currentState)
    {
        var states = await GetStatesAsync(entityId);
        var state = states.FirstOrDefault(s => s.Name == (currentState ?? DraftState));
        if (state == null) return new List<WorkflowTransition>();

        return await _context.WorkflowTransitions
            .AsNoTracking()
            .Include(t => t.ToState)
            .Where(t => t.EntityDefinitionId == entityId && t.FromStateId == state.Id)
            .ToListAsync();
    }

    public async Task<WorkflowTransition?> FindTransitionAsync(
        Guid entityId,
        string? currentState,
        string action)
    {
        var available = await GetAvailableTransitionsAsync(entityId, currentState);
        return available.FirstOrDefault(
            t => string.Equals(t.Action, action, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Reads a record's current state, or null if the record does not exist.</summary>
    public async Task<string?> GetCurrentStateAsync(EntityDefinition entity, Guid recordId)
    {
        await using var command = CreateCommand(
            $"SELECT \"workflow_state\" FROM \"{entity.TableName}\" WHERE \"id\" = @id");
        AddParameter(command, "id", recordId);

        var result = await command.ExecuteScalarAsync();
        return result is DBNull or null ? null : result.ToString();
    }

    /// <summary>
    /// Performs a transition. A move rewrites the record's state; an amendment leaves the
    /// original alone and produces a new draft that points back at it.
    /// </summary>
    public async Task<TransitionResult> ExecuteAsync(
        EntityDefinition entity,
        IReadOnlyList<FieldDefinition> fields,
        Guid recordId,
        WorkflowTransition transition)
    {
        if (!transition.CreatesAmendment)
        {
            var target = transition.ToState?.Name
                         ?? (await GetStatesAsync(entity.Id))
                             .FirstOrDefault(s => s.Id == transition.ToStateId)?.Name;

            if (target == null)
            {
                return TransitionResult.Failed("Transition has no target state.");
            }

            await using var update = CreateCommand(
                $"UPDATE \"{entity.TableName}\" " +
                "SET \"workflow_state\" = @state, \"modified_at\" = @modified " +
                "WHERE \"id\" = @id");
            AddParameter(update, "state", target);
            AddParameter(update, "modified", DateTime.UtcNow);
            AddParameter(update, "id", recordId);

            var affected = await update.ExecuteNonQueryAsync();
            return affected == 0
                ? TransitionResult.Failed("Record not found.")
                : TransitionResult.Moved(target);
        }

        return await CreateAmendmentAsync(entity, fields, recordId);
    }

    /// <summary>
    /// Copies a cancelled document into a new draft, child rows included.
    ///
    /// The original is deliberately left cancelled. A cancelled document is a record that
    /// something was withdrawn, and reopening it in place would erase that; the replacement
    /// carries <c>amended_from</c> so the chain stays visible.
    /// </summary>
    private async Task<TransitionResult> CreateAmendmentAsync(
        EntityDefinition entity,
        IReadOnlyList<FieldDefinition> fields,
        Guid recordId)
    {
        var copyable = fields
            .Where(f => f.FieldType != FieldType.Table && !f.IsUnique)
            .ToList();

        var source = await ReadRecordAsync(entity, copyable, recordId);
        if (source == null)
        {
            return TransitionResult.Failed("Record not found.");
        }

        // Every path that writes record data validates. This one used to be the exception:
        // a raw INSERT that happened to be safe only because it copied data that was valid
        // when it was first written. If a rule has been tightened since, the amendment
        // should say so rather than quietly creating a record that breaks it.
        var childRows = new Dictionary<string, List<Dictionary<string, object>>>(
            StringComparer.OrdinalIgnoreCase);

        var sourceChildren = await _childTables.LoadChildrenAsync(fields, recordId);
        foreach (var (collection, rows) in sourceChildren)
        {
            childRows[collection] = rows
                .Select(row => row
                    .Where(kv => kv.Key != "id" && kv.Value != null)
                    .ToDictionary(kv => kv.Key, kv => kv.Value!))
                .ToList();
        }

        var errors = await _validator.ValidateAsync(
            entity,
            fields,
            FlattenForValidation(source),
            isPartialUpdate: false,
            existingRecordId: null,
            childRows: childRows);

        if (errors.Count > 0)
        {
            var summary = string.Join("; ", errors.Select(e => e.Message));
            return TransitionResult.Failed(
                $"This record no longer satisfies current rules, so it cannot be amended: {summary}");
        }

        var newId = Guid.NewGuid();
        var columns = new List<string> { "\"id\"", "\"created_at\"", "\"modified_at\"",
                                         "\"workflow_state\"", "\"amended_from\"" };
        var values = new List<string> { "@id", "@created_at", "@modified_at",
                                        "@workflow_state", "@amended_from" };

        var parameters = new Dictionary<string, object?>
        {
            ["id"] = newId,
            ["created_at"] = DateTime.UtcNow,
            ["modified_at"] = DateTime.UtcNow,
            ["workflow_state"] = DraftState,
            ["amended_from"] = recordId
        };

        foreach (var field in copyable.Where(f => f.StorageMode == StorageMode.Column))
        {
            if (!source.TryGetValue(field.FieldName, out var value)) continue;

            columns.Add($"\"{field.FieldName}\"");
            values.Add($"@{field.FieldName}");
            parameters[field.FieldName] = value;
        }

        // Carry the JSONB blob across whole, so runtime-defined fields survive the copy.
        if (source.TryGetValue("custom_data", out var customData) && customData != null)
        {
            columns.Add("\"custom_data\"");
            values.Add("@custom_data::jsonb");
            parameters["custom_data"] = customData.ToString();
        }

        await using (var insert = CreateCommand(
            $"INSERT INTO \"{entity.TableName}\" ({string.Join(", ", columns)}) " +
            $"VALUES ({string.Join(", ", values)})"))
        {
            foreach (var (name, value) in parameters)
            {
                AddParameter(insert, name, value);
            }
            await insert.ExecuteNonQueryAsync();
        }

        // Line items are part of the document, so an amendment starts with a copy of them.
        foreach (var field in fields.Where(ChildTableService.IsChildTableField))
        {
            if (!childRows.TryGetValue(field.FieldName, out var copies) || copies.Count == 0) continue;

            var childEntity = await _childTables.ResolveChildEntityAsync(field);
            if (childEntity == null) continue;

            await _childTables.ReplaceChildrenAsync(childEntity, newId, copies);
        }

        return TransitionResult.Amended(newId);
    }

    private async Task<Dictionary<string, object?>?> ReadRecordAsync(
        EntityDefinition entity,
        IReadOnlyList<FieldDefinition> fields,
        Guid recordId)
    {
        var columnFields = fields.Where(f => f.StorageMode == StorageMode.Column).ToList();
        var selected = columnFields.Select(f => $"\"{f.FieldName}\"").ToList();

        // Every JsonbKey field lives inside this one column. Selecting only the real columns
        // meant an amendment silently dropped every field added through the admin API — which
        // is all of them, for any entity defined at runtime.
        selected.Add("\"custom_data\"");

        var selectList = string.Join(", ", selected);

        await using var command = CreateCommand(
            $"SELECT {selectList} FROM \"{entity.TableName}\" WHERE \"id\" = @id");
        AddParameter(command, "id", recordId);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;

        var record = new Dictionary<string, object?>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            record[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        }
        return record;
    }

    /// <summary>
    /// Presents a stored row the way a caller would have sent it: real columns as-is, and
    /// the JSONB blob unpacked into individual fields, so validation sees the same shape
    /// either way.
    /// </summary>
    private static Dictionary<string, object> FlattenForValidation(
        IReadOnlyDictionary<string, object?> source)
    {
        var flat = new Dictionary<string, object>();

        foreach (var (key, value) in source)
        {
            if (key == "custom_data" || value == null) continue;
            flat[key] = value;
        }

        if (source.TryGetValue("custom_data", out var raw) && raw != null)
        {
            try
            {
                var parsed = System.Text.Json.JsonSerializer
                    .Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(raw.ToString()!);

                foreach (var (key, element) in parsed ?? new())
                {
                    var value = JsonValueNormalizer.NormalizeValue(element);
                    if (value is not DBNull) flat[key] = value;
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // A blob that will not parse is reported by validation as missing fields,
                // which is the honest outcome.
            }
        }

        return flat;
    }

    private DbCommand CreateCommand(string sql)
    {
        var connection = _context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        var command = connection.CreateCommand();
        command.CommandText = sql;

        var transaction = _context.Database.CurrentTransaction;
        if (transaction != null)
        {
            command.Transaction = transaction.GetDbTransaction();
        }

        return command;
    }

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
