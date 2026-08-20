using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Hera.Infrastructure;
using Hera.Infrastructure.Services;
using Hera.Core.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using System.Text.Json;
using Hera.Core.Expressions;
using Hera.Core.Permissions;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace Hera.API.Controllers;

[ApiController]
[Route("api/v1/data/{entity}")]
[Authorize]
public class DataController : ControllerBase
{
    private readonly HeraDbContext _context;
    private readonly IPermissionService _permissionService;
    private readonly ChildTableService _childTables;
    private readonly RecordValidator _validator;
    private readonly WorkflowService _workflow;
    private readonly TreeService _tree;
    // Modules contribute checks; the engine runs them without knowing what they are for.
    private readonly IEnumerable<ITransitionGuard> _transitionGuards;
    // What a transition *means* to a module, as opposed to whether it is allowed.
    private readonly IEnumerable<ITransitionEffect> _transitionEffects;

    public DataController(
        HeraDbContext context,
        IPermissionService permissionService,
        ChildTableService childTables,
        RecordValidator validator,
        WorkflowService workflow,
        TreeService tree,
        IEnumerable<ITransitionGuard> transitionGuards,
        IEnumerable<ITransitionEffect> transitionEffects)
    {
        _context = context;
        _permissionService = permissionService;
        _childTables = childTables;
        _validator = validator;
        _workflow = workflow;
        _tree = tree;
        _transitionGuards = transitionGuards;
        _transitionEffects = transitionEffects;
    }

    /// <summary>
    /// Blocks edits to a record whose state has closed it for changes.
    ///
    /// This is what makes a submittable document mean anything: once submitted it stops
    /// being a working draft and becomes a record of something that happened. Without this,
    /// the state value moves but nothing about the record is actually protected.
    /// </summary>
    private async Task<IActionResult?> RejectIfLockedAsync(EntityDefinition entityDef, Guid id)
    {
        if (!entityDef.IsSubmittable) return null;

        var state = await _workflow.GetCurrentStateAsync(entityDef, id);
        if (state == null) return null; // Missing record; the write itself reports it.

        if (await _workflow.AllowsEditAsync(entityDef, state))
        {
            return null;
        }

        return StatusCode(409, new
        {
            error = $"This record is {state} and cannot be changed. " +
                    "Cancel it and amend to make a correction."
        });
    }

    /// <summary>
    /// Checks a proposed position in the hierarchy. A cycle has to be impossible rather than
    /// merely unlikely, because every recursive query over the tree would then run forever.
    /// </summary>
    private async Task<IActionResult?> ValidateParentAsync(
        EntityDefinition entityDef,
        Guid? recordId,
        IReadOnlyDictionary<string, object> values)
    {
        if (!entityDef.IsTree || !values.TryGetValue("parent_id", out var raw)) return null;
        if (raw is null or DBNull) return null;

        if (!Guid.TryParse(raw.ToString(), out var parentId))
        {
            return ValidationFailed(new List<ValidationError>
            {
                new("parent_id", "parent_id must be a record id.")
            });
        }

        var error = await _tree.ValidateParentAsync(entityDef, recordId, parentId);
        return error == null
            ? null
            : ValidationFailed(new List<ValidationError> { new("parent_id", error) });
    }

    private IActionResult ValidationFailed(List<ValidationError> errors) =>
        BadRequest(new
        {
            error = "Validation failed",
            errors = errors.Select(e => new { field = e.Field, message = e.Message })
        });

    /// <summary>
    /// Validates the parent record and every child row it carries, so a bad line item is
    /// reported before anything is written rather than surfacing as a database error midway.
    /// </summary>
    private async Task<IActionResult?> ValidateAsync(
        EntityDefinition entityDef,
        Dictionary<string, object> normalized,
        IReadOnlyDictionary<string, object> rawValues,
        bool isPartialUpdate,
        Guid? existingId)
    {
        // Parse the child collections once: they are needed both to validate each row and
        // to fold into any aggregate rule the parent carries.
        var childRows = new Dictionary<string, List<Dictionary<string, object>>>(
            StringComparer.OrdinalIgnoreCase);

        var errors = new List<ValidationError>();

        foreach (var field in entityDef.Fields.Where(ChildTableService.IsChildTableField))
        {
            if (!rawValues.TryGetValue(field.FieldName, out var raw)) continue;

            var childEntity = await _childTables.ResolveChildEntityAsync(field);
            if (childEntity == null) continue;

            var rows = JsonValueNormalizer.AsRowList(raw);
            childRows[field.FieldName] = rows;

            var childFields = childEntity.Fields.ToList();
            for (var i = 0; i < rows.Count; i++)
            {
                // A child row is always sent whole, so it is never a partial update.
                var rowErrors = await _validator.ValidateAsync(
                    childEntity, childFields, rows[i], isPartialUpdate: false);

                errors.AddRange(rowErrors.Select(e => e with
                {
                    Field = $"{field.FieldName}[{i}].{e.Field}"
                }));
            }
        }

        errors.AddRange(await _validator.ValidateAsync(
            entityDef, entityDef.Fields.ToList(), normalized, isPartialUpdate, existingId, childRows));

        return errors.Count > 0 ? ValidationFailed(errors) : null;
    }

    /// <summary>
    /// Writes the child rows for whichever Table fields the request actually mentioned.
    /// A Table field the caller omitted is left untouched — treating absence as an empty
    /// array would make any partial update silently delete every line item.
    /// </summary>
    private async Task<IActionResult?> WriteChildTablesAsync(
        EntityDefinition entityDef,
        Guid parentId,
        Dictionary<string, object> values)
    {
        foreach (var field in entityDef.Fields.Where(ChildTableService.IsChildTableField))
        {
            if (!values.TryGetValue(field.FieldName, out var raw)) continue;

            var childEntity = await _childTables.ResolveChildEntityAsync(field);
            if (childEntity == null)
            {
                return BadRequest(new
                {
                    error = $"Field '{field.FieldName}' refers to unknown child entity '{field.Options}'."
                });
            }

            var rows = JsonValueNormalizer.AsRowList(raw);

            foreach (var row in rows)
            {
                var brokenLinks = await _childTables.FindBrokenLinksAsync(childEntity.Fields, row);
                if (brokenLinks.Count > 0)
                {
                    return BadRequest(new
                    {
                        error = $"{field.FieldName}: no record found for {string.Join(", ", brokenLinks)}"
                    });
                }
            }

            await _childTables.ReplaceChildrenAsync(childEntity, parentId, rows);
        }

        return null;
    }

    /// <summary>
    /// The caller's id, taken from the validated token's subject claim. The signature is
    /// checked by the authentication middleware before this runs, so the value is trusted.
    /// </summary>
    private Guid? GetUserId()
    {
        var subject = User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                      ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        return Guid.TryParse(subject, out var userId) ? userId : null;
    }

    private IActionResult DenyAccess() => StatusCode(403, new { error = "Access denied" });

    /// <summary>
    /// Reads the If-Match header as the record version the caller believes it is updating.
    /// Absent means no concurrency check was requested.
    /// </summary>
    private DateTime? ParseIfMatch()
    {
        var header = Request.Headers.IfMatch.ToString().Trim().Trim('"');
        if (string.IsNullOrEmpty(header)) return null;

        return DateTime.TryParse(
            header,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind,
            out var parsed)
            ? parsed
            : null;
    }

    private async Task<bool> RecordExistsAsync(EntityDefinition entityDef, Guid id)
    {
        var result = await ExecuteScalarAsync(
            $"SELECT 1 FROM \"{entityDef.TableName}\" WHERE \"id\" = @id LIMIT 1",
            new Dictionary<string, object> { ["id"] = id });

        return result != null;
    }

    /// <summary>
    /// Turns a database-level rejection of the caller's data into a 400 naming the problem.
    ///
    /// Postgres enforces constraints the application also checks, and a few it alone can
    /// judge. When one fires, the caller sent something invalid — reporting that as a 500
    /// quoting an SQL state code blames the server for a client mistake and tells nobody
    /// anything useful.
    /// </summary>
    private IActionResult? TranslateDataError(Exception ex)
    {
        if (ex is InvalidValueException invalid)
        {
            return BadRequest(new { error = invalid.Message });
        }

        var postgres = ex as Npgsql.PostgresException
                       ?? ex.InnerException as Npgsql.PostgresException;

        if (postgres == null) return null;

        var message = postgres.SqlState switch
        {
            "22001" => "A value is too long for its field.",
            "22003" => "A number is too large for its field.",
            "22007" or "22008" => "A date value is not valid.",
            "22021" => "A text value contains characters that cannot be stored.",
            "22P02" => "A value is not valid for its field type.",
            "23502" => "A required value is missing.",
            "23505" => "That value is already used and must be unique.",
            "23514" => "A value breaks a constraint on its field.",
            _ => null
        };

        return message == null ? null : BadRequest(new { error = message });
    }

    private System.Data.Common.DbCommand CreateCommand(
        string sql,
        IReadOnlyDictionary<string, object> parameters)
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

        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    private async Task<object?> ExecuteScalarAsync(string sql, IReadOnlyDictionary<string, object> parameters)
    {
        await using var command = CreateCommand(sql, parameters);
        return await command.ExecuteScalarAsync();
    }

    private async Task<int> ExecuteNonQueryAsync(string sql, IReadOnlyDictionary<string, object> parameters)
    {
        await using var command = CreateCommand(sql, parameters);
        return await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Rejects a write that touches fields the caller may not set. Unlike reads — where an
    /// unreadable field is quietly omitted — a write naming a forbidden field fails loudly,
    /// because silently dropping it would look like the value was saved.
    /// </summary>
    private IActionResult? RejectForbiddenWrites(
        EntityAccess access,
        PermissionType permission,
        Dictionary<string, object> values)
    {
        var writable = access.AllowedFields(permission);
        if (writable == null)
        {
            return null;
        }

        var forbidden = values.Keys.Where(k => !writable.Contains(k)).ToList();
        return forbidden.Count == 0
            ? null
            : StatusCode(403, new
            {
                error = $"Not permitted to set: {string.Join(", ", forbidden)}"
            });
    }

    private static Dictionary<string, object> NormalizeValues(Dictionary<string, object> values)
        => JsonValueNormalizer.Normalize(values);

    /// <summary>
    /// GET /api/v1/data/{entity}
    /// Query records with optional filtering, field selection, sorting, pagination
    /// Params: fields=col1,col2 | filter=status=='Submitted' | sort=-created_at | limit=50 | cursor=...
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> ListRecords(
        string entity,
        [FromQuery] string? fields = null,
        [FromQuery] string? filter = null,
        [FromQuery] string? sort = null,
        [FromQuery] int? limit = null,
        [FromQuery] string? cursor = null)
    {
        try
        {
            var userId = GetUserId();
            if (userId == null)
                return Unauthorized(new { error = "User ID not found in token" });

            // Load entity definition
            var entityDef = await _context.EntityDefinitions
                .Include(e => e.Fields)
                .FirstOrDefaultAsync(e => e.Name == entity);

            if (entityDef == null)
            {
                return NotFound(new { error = $"Entity '{entity}' not found" });
            }

            var access = await _permissionService.GetAccessAsync(userId.Value, entity);
            if (!access.Allows(PermissionType.Read))
            {
                return DenyAccess();
            }

            // Build query
            var queryBuilder = new QueryBuilder(entityDef, entityDef.Fields.ToList());
            queryBuilder.RestrictToFields(access.AllowedFields(PermissionType.Read));

            var (rowPredicate, _) = _permissionService.BuildRowPredicate(
                access, PermissionType.Read, userId.Value, entityDef.Fields, queryBuilder.Parameters);
            queryBuilder.PermissionPredicate(rowPredicate);

            if (!string.IsNullOrEmpty(fields))
            {
                var fieldList = fields.Split(',').Select(f => f.Trim()).ToList();
                queryBuilder.SelectFields(fieldList);
            }
            else
            {
                queryBuilder.SelectFields(null); // Defaults to in_list_view fields
            }

            queryBuilder.Filter(filter);

            if (!string.IsNullOrEmpty(sort))
            {
                var sortFields = ParseSortFields(sort);
                queryBuilder.Sort(sortFields);
            }

            if (limit.HasValue)
            {
                queryBuilder.Limit(limit.Value);
            }

            queryBuilder.WithCursor(cursor);

            // Execute query
            var (sql, parameters) = queryBuilder.BuildSelectQuery();
            var connection = _context.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync();
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = sql;
                foreach (var (key, value) in parameters)
                {
                    var param = command.CreateParameter();
                    param.ParameterName = key;
                    param.Value = value;
                    command.Parameters.Add(param);
                }

                using (var reader = await command.ExecuteReaderAsync())
                {
                    var records = new List<Dictionary<string, object>>();
                    var columnNames = new List<string>();

                    // Read schema
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        columnNames.Add(reader.GetName(i));
                    }

                    // Read rows
                    while (await reader.ReadAsync())
                    {
                        var record = new Dictionary<string, object>();
                        for (int i = 0; i < reader.FieldCount; i++)
                        {
                            record[columnNames[i]] = reader.IsDBNull(i) ? null! : reader.GetValue(i);
                        }
                        records.Add(record);
                    }

                    // The query asked for one row beyond the page so the extra row's
                    // presence answers "is there a next page?" without a COUNT.
                    var pageSize = queryBuilder.EffectiveLimit;
                    var hasMore = records.Count > pageSize;
                    if (hasMore)
                    {
                        records = records.Take(pageSize).ToList();
                    }

                    var nextCursor = hasMore && records.Count > 0
                        ? queryBuilder.BuildCursorFor(records[^1])
                        : null;

                    return Ok(new
                    {
                        entity,
                        count = records.Count,
                        hasMore,
                        nextCursor,
                        records
                    });
                }
            }
        }
        catch (ExpressionCompilationException ex)
        {
            // A bad filter, sort, or field list is a client error, not a server fault.
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return TranslateDataError(ex) ?? StatusCode(500, new { error = ex.Message });
        }
    }

    /// <summary>
    /// GET /api/v1/data/{entity}/{id}
    /// Fetch a single record by ID
    /// </summary>
    [HttpGet("{id}")]
    public async Task<IActionResult> GetRecord(string entity, Guid id)
    {
        try
        {
            var userId = GetUserId();
            if (userId == null)
                return Unauthorized(new { error = "User ID not found in token" });

            var entityDef = await _context.EntityDefinitions
                .Include(e => e.Fields)
                .FirstOrDefaultAsync(e => e.Name == entity);

            if (entityDef == null)
            {
                return NotFound(new { error = $"Entity '{entity}' not found" });
            }

            var access = await _permissionService.GetAccessAsync(userId.Value, entity);
            if (!access.Allows(PermissionType.Read))
            {
                return DenyAccess();
            }

            var queryBuilder = new QueryBuilder(entityDef, entityDef.Fields.ToList());
            queryBuilder.RestrictToFields(access.AllowedFields(PermissionType.Read));

            var (rowPredicate, _) = _permissionService.BuildRowPredicate(
                access, PermissionType.Read, userId.Value, entityDef.Fields, queryBuilder.Parameters);
            queryBuilder.PermissionPredicate(rowPredicate);

            queryBuilder.SelectFields(entityDef.Fields.Select(f => f.FieldName).ToList()); // All readable fields
            var (sql, parameters) = queryBuilder.BuildSelectByIdQuery(id);

            var connection = _context.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync();
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = sql;
                foreach (var (key, value) in parameters)
                {
                    var param = command.CreateParameter();
                    param.ParameterName = key;
                    param.Value = value;
                    command.Parameters.Add(param);
                }

                using (var reader = await command.ExecuteReaderAsync())
                {
                    if (!await reader.ReadAsync())
                    {
                        return NotFound(new { error = "Record not found" });
                    }

                    var record = new Dictionary<string, object?>();
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        record[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                    }

                    // The reader must be closed before the child queries reuse the connection.
                    await reader.CloseAsync();

                    // Child rows come back with the single record but not with the list —
                    // one query per Table field per row would turn a list into hundreds.
                    var children = await _childTables.LoadChildrenAsync(entityDef.Fields, id);
                    foreach (var (fieldName, rows) in children)
                    {
                        record[fieldName] = rows;
                    }

                    return Ok(new { entity, record });
                }
            }
        }
        catch (ExpressionCompilationException ex)
        {
            // A bad filter, sort, or field list is a client error, not a server fault.
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return TranslateDataError(ex) ?? StatusCode(500, new { error = ex.Message });
        }
    }

    /// <summary>
    /// POST /api/v1/data/{entity}
    /// Create a new record
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> CreateRecord(string entity, [FromBody] Dictionary<string, object> values)
    {
        try
        {
            var userId = GetUserId();
            if (userId == null)
                return Unauthorized(new { error = "User ID not found in token" });

            var entityDef = await _context.EntityDefinitions
                .Include(e => e.Fields)
                .FirstOrDefaultAsync(e => e.Name == entity);

            if (entityDef == null)
            {
                return NotFound(new { error = $"Entity '{entity}' not found" });
            }

            var access = await _permissionService.GetAccessAsync(userId.Value, entity);
            if (!access.Allows(PermissionType.Create))
            {
                return DenyAccess();
            }

            var rejected = RejectForbiddenWrites(access, PermissionType.Create, values);
            if (rejected != null)
            {
                return rejected;
            }

            var normalized = NormalizeValues(values);

            var invalid = await ValidateAsync(entityDef, normalized, values, isPartialUpdate: false, null);
            if (invalid != null) return invalid;

            var badParent = await ValidateParentAsync(entityDef, null, normalized);
            if (badParent != null) return badParent;

            var brokenLinks = await _childTables.FindBrokenLinksAsync(entityDef.Fields, normalized);
            if (brokenLinks.Count > 0)
            {
                return BadRequest(new
                {
                    error = $"No record found for {string.Join(", ", brokenLinks)}"
                });
            }

            var queryBuilder = new QueryBuilder(entityDef, entityDef.Fields.ToList());
            var (sql, parameters) = queryBuilder.BuildInsertQuery(normalized);

            // The parent and its child rows are one write. Without a transaction a failure
            // partway through leaves an invoice with half its line items.
            await using var transaction = await _context.Database.BeginTransactionAsync();

            var newId = await ExecuteScalarAsync(sql, parameters);
            if (newId is not Guid parentId)
            {
                await transaction.RollbackAsync();
                return StatusCode(500, new { error = "Insert did not return an id" });
            }

            var childFailure = await WriteChildTablesAsync(entityDef, parentId, values);
            if (childFailure != null)
            {
                await transaction.RollbackAsync();
                return childFailure;
            }

            await transaction.CommitAsync();
            return Created($"/api/v1/data/{entity}/{parentId}", new { id = parentId });
        }
        catch (ExpressionCompilationException ex)
        {
            // A bad filter, sort, or field list is a client error, not a server fault.
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return TranslateDataError(ex) ?? StatusCode(500, new { error = ex.Message });
        }
    }

    /// <summary>
    /// PATCH /api/v1/data/{entity}/{id}
    /// Update a record
    /// </summary>
    [HttpPatch("{id}")]
    public async Task<IActionResult> UpdateRecord(string entity, Guid id, [FromBody] Dictionary<string, object> values)
    {
        try
        {
            var userId = GetUserId();
            if (userId == null)
                return Unauthorized(new { error = "User ID not found in token" });

            var entityDef = await _context.EntityDefinitions
                .Include(e => e.Fields)
                .FirstOrDefaultAsync(e => e.Name == entity);

            if (entityDef == null)
            {
                return NotFound(new { error = $"Entity '{entity}' not found" });
            }

            var access = await _permissionService.GetAccessAsync(userId.Value, entity);
            if (!access.Allows(PermissionType.Write))
            {
                return DenyAccess();
            }

            var rejected = RejectForbiddenWrites(access, PermissionType.Write, values);
            if (rejected != null)
            {
                return rejected;
            }

            var locked = await RejectIfLockedAsync(entityDef, id);
            if (locked != null) return locked;

            var queryBuilder = new QueryBuilder(entityDef, entityDef.Fields.ToList());
            var (rowPredicate, _) = _permissionService.BuildRowPredicate(
                access, PermissionType.Write, userId.Value, entityDef.Fields, queryBuilder.Parameters);
            queryBuilder.PermissionPredicate(rowPredicate);

            var normalized = NormalizeValues(values);

            var invalid = await ValidateAsync(entityDef, normalized, values, isPartialUpdate: true, id);
            if (invalid != null) return invalid;

            var badParent = await ValidateParentAsync(entityDef, id, normalized);
            if (badParent != null) return badParent;

            var brokenLinks = await _childTables.FindBrokenLinksAsync(entityDef.Fields, normalized);
            if (brokenLinks.Count > 0)
            {
                return BadRequest(new
                {
                    error = $"No record found for {string.Join(", ", brokenLinks)}"
                });
            }

            // If-Match carries the modified_at the caller last read, and is required.
            //
            // Making it optional would leave the unsafe path as the default: any caller that
            // forgets silently overwrites whatever changed underneath it, with nothing in
            // the response to suggest anything was lost. Refusing the request is the only
            // version of this that fails loudly.
            var expectedVersion = ParseIfMatch();
            if (expectedVersion == null)
            {
                return StatusCode(428, new
                {
                    error = "This update needs an If-Match header carrying the modified_at " +
                            "value you read, so a concurrent change cannot be overwritten " +
                            "unnoticed."
                });
            }

            var (sql, parameters) = queryBuilder
                .ExpectUnchangedSince(expectedVersion)
                .BuildUpdateQuery(id, normalized);

            await using var transaction = await _context.Database.BeginTransactionAsync();

            var rowsAffected = await ExecuteNonQueryAsync(sql, parameters);
            if (rowsAffected == 0)
            {
                await transaction.RollbackAsync();

                // Nothing matched. Distinguish "someone else changed it" from "it is not
                // there" — but only when the caller asked for the check, and only for a
                // record they can already see, so this cannot be used to probe.
                if (await RecordExistsAsync(entityDef, id))
                {
                    return StatusCode(412, new
                    {
                        error = "This record changed since you loaded it. " +
                                "Reload and reapply your changes."
                    });
                }

                return NotFound(new { error = "Record not found" });
            }

            var childFailure = await WriteChildTablesAsync(entityDef, id, values);
            if (childFailure != null)
            {
                await transaction.RollbackAsync();
                return childFailure;
            }

            await transaction.CommitAsync();
            return Ok(new { id, updated = true });
        }
        catch (ExpressionCompilationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
        }
    }

    /// <summary>
    /// DELETE /api/v1/data/{entity}/{id}
    /// Delete a record
    /// </summary>
    [HttpDelete("{id}")]
    public async Task<IActionResult> DeleteRecord(string entity, Guid id)
    {
        try
        {
            var userId = GetUserId();
            if (userId == null)
                return Unauthorized(new { error = "User ID not found in token" });

            var entityDef = await _context.EntityDefinitions
                .FirstOrDefaultAsync(e => e.Name == entity);

            if (entityDef == null)
            {
                return NotFound(new { error = $"Entity '{entity}' not found" });
            }

            var access = await _permissionService.GetAccessAsync(userId.Value, entity);
            if (!access.Allows(PermissionType.Delete))
            {
                return DenyAccess();
            }

            var locked = await RejectIfLockedAsync(entityDef, id);
            if (locked != null) return locked;

            var deleteFields = await _context.FieldDefinitions
                .Where(f => f.EntityDefinitionId == entityDef.Id)
                .ToListAsync();

            var queryBuilder = new QueryBuilder(entityDef, deleteFields);
            var (rowPredicate, _) = _permissionService.BuildRowPredicate(
                access, PermissionType.Delete, userId.Value, deleteFields, queryBuilder.Parameters);
            queryBuilder.PermissionPredicate(rowPredicate);

            var (sql, parameters) = queryBuilder.BuildDeleteQuery(id);

            var connection = _context.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync();
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = sql;
                foreach (var (key, value) in parameters)
                {
                    var param = command.CreateParameter();
                    param.ParameterName = key;
                    param.Value = value;
                    command.Parameters.Add(param);
                }

                var rowsDeleted = await command.ExecuteNonQueryAsync();
                return Ok(new { id, deleted = rowsDeleted > 0 });
            }
        }
        catch (ExpressionCompilationException ex)
        {
            // A bad filter, sort, or field list is a client error, not a server fault.
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return TranslateDataError(ex) ?? StatusCode(500, new { error = ex.Message });
        }
    }

    private List<(string Field, bool Descending)> ParseSortFields(string sortParam)
    {
        var result = new List<(string, bool)>();
        var fields = sortParam.Split(',');

        foreach (var field in fields)
        {
            var trimmed = field.Trim();
            if (trimmed.StartsWith('-'))
            {
                result.Add((trimmed.Substring(1), true));
            }
            else
            {
                result.Add((trimmed, false));
            }
        }

        return result;
    }

    /// <summary>
    /// POST /api/v1/data/{entity}/{id}/transition/{transitionName}
    ///
    /// Moves a record through its lifecycle. Deliberately not a PATCH of workflow_state:
    /// a transition is a distinct operation with its own permission, its own legality rules
    /// about where it may be performed from, and — for amend — a different outcome entirely.
    /// Letting callers write the state column directly would bypass all of that.
    /// </summary>
    [HttpPost("{id}/transition/{transitionName}")]
    public async Task<IActionResult> Transition(string entity, Guid id, string transitionName)
    {
        try
        {
            var userId = GetUserId();
            if (userId == null)
                return Unauthorized(new { error = "User ID not found in token" });

            var entityDef = await _context.EntityDefinitions
                .Include(e => e.Fields)
                .FirstOrDefaultAsync(e => e.Name == entity);

            if (entityDef == null)
            {
                return NotFound(new { error = $"Entity '{entity}' not found" });
            }

            var access = await _permissionService.GetAccessAsync(userId.Value, entity);

            // Reading is the baseline: you cannot act on a record you cannot see.
            if (!access.Allows(PermissionType.Read))
            {
                return DenyAccess();
            }

            if (!entityDef.IsSubmittable)
            {
                return BadRequest(new { error = $"'{entity}' has no workflow." });
            }

            var currentState = await _workflow.GetCurrentStateAsync(entityDef, id);
            if (currentState == null)
            {
                return NotFound(new { error = "Record not found" });
            }

            var transition = await _workflow.FindTransitionAsync(entityDef.Id, currentState, transitionName);
            if (transition == null)
            {
                var available = await _workflow.GetAvailableTransitionsAsync(entityDef.Id, currentState);
                return BadRequest(new
                {
                    error = $"'{transitionName}' is not possible from {currentState}.",
                    available = available.Select(t => t.Action)
                });
            }

            // Each transition names the permission it needs, so submitting and cancelling
            // stay separately grantable.
            if (!access.Allows(transition.RequiredPermission))
            {
                return DenyAccess();
            }

            // Modules may refuse a transition for reasons the engine cannot express — a rule
            // depending on a linked record, say. Every applicable guard runs and every problem
            // is collected, so someone fixing a record sees the whole list rather than one
            // problem per attempt.
            var blockers = new List<string>();
            foreach (var guard in _transitionGuards.Where(g => g.AppliesTo(entityDef, transitionName)))
            {
                blockers.AddRange(await guard.CheckAsync(entityDef, id));
            }

            if (blockers.Count > 0)
            {
                return BadRequest(new
                {
                    error = $"This record cannot be {transitionName}ted",
                    problems = blockers
                });
            }

            await using var dbTransaction = await _context.Database.BeginTransactionAsync();

            var result = await _workflow.ExecuteAsync(
                entityDef, entityDef.Fields.ToList(), id, transition);

            if (!result.Success)
            {
                await dbTransaction.RollbackAsync();
                return BadRequest(new { error = result.Error });
            }

            // Effects run inside the same transaction, so a failure here takes the
            // transition with it rather than leaving a submitted record with none of its
            // consequences applied.
            foreach (var effect in _transitionEffects.Where(e => e.AppliesTo(entityDef, transitionName)))
            {
                await effect.ApplyAsync(entityDef, id);
            }

            await dbTransaction.CommitAsync();

            return result.NewRecordId is Guid newId
                ? Created($"/api/v1/data/{entity}/{newId}", new
                {
                    id = newId,
                    amendedFrom = id,
                    state = WorkflowService.DraftState
                })
                : Ok(new { id, state = result.NewState });
        }
        catch (ExpressionCompilationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
        }
    }

    /// <summary>
    /// GET /api/v1/data/{entity}/{id}/transitions
    ///
    /// What this user could do to this record right now. The form uses it to decide which
    /// buttons to show, rather than guessing at the lifecycle client-side.
    /// </summary>
    [HttpGet("{id}/transitions")]
    public async Task<IActionResult> GetTransitions(string entity, Guid id)
    {
        var userId = GetUserId();
        if (userId == null)
            return Unauthorized(new { error = "User ID not found in token" });

        var entityDef = await _context.EntityDefinitions
            .FirstOrDefaultAsync(e => e.Name == entity);

        if (entityDef == null)
        {
            return NotFound(new { error = $"Entity '{entity}' not found" });
        }

        var access = await _permissionService.GetAccessAsync(userId.Value, entity);
        if (!access.Allows(PermissionType.Read))
        {
            return DenyAccess();
        }

        if (!entityDef.IsSubmittable)
        {
            return Ok(new { state = (string?)null, editable = true, transitions = Array.Empty<object>() });
        }

        var currentState = await _workflow.GetCurrentStateAsync(entityDef, id);
        if (currentState == null)
        {
            return NotFound(new { error = "Record not found" });
        }

        var available = await _workflow.GetAvailableTransitionsAsync(entityDef.Id, currentState);

        return Ok(new
        {
            state = currentState,
            editable = await _workflow.AllowsEditAsync(entityDef, currentState),
            transitions = available
                .Where(t => access.Allows(t.RequiredPermission))
                .Select(t => new
                {
                    action = t.Action,
                    to = t.ToState?.Name,
                    createsAmendment = t.CreatesAmendment
                })
        });
    }
}
