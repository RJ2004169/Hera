using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Hera.Infrastructure;
using Hera.Infrastructure.Services;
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

    public DataController(HeraDbContext context, IPermissionService permissionService)
    {
        _context = context;
        _permissionService = permissionService;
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

    /// <summary>
    /// ASP.NET Core binds a JSON request body to Dictionary&lt;string, object&gt; using boxed
    /// System.Text.Json.JsonElement values, not native CLR types. Passing a JsonElement straight
    /// to Npgsql serializes it with its JSON quoting still embedded (e.g. a string becomes
    /// literally `"John"` including the quote characters in the stored text). Convert every
    /// value to its natural CLR type before it reaches QueryBuilder.
    /// </summary>
    private static Dictionary<string, object> NormalizeValues(Dictionary<string, object> values)
    {
        var result = new Dictionary<string, object>();
        foreach (var (key, value) in values)
        {
            result[key] = NormalizeValue(value);
        }
        return result;
    }

    private static object NormalizeValue(object value)
    {
        if (value is not JsonElement element)
            return value;

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString()!,
            JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => DBNull.Value,
            _ => element.GetRawText()
        };
    }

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
            await connection.OpenAsync();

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
            return StatusCode(500, new { error = ex.Message });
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
            await connection.OpenAsync();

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

                    var record = new Dictionary<string, object>();
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        record[reader.GetName(i)] = reader.IsDBNull(i) ? null! : reader.GetValue(i);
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
            return StatusCode(500, new { error = ex.Message });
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

            var queryBuilder = new QueryBuilder(entityDef, entityDef.Fields.ToList());
            var (sql, parameters) = queryBuilder.BuildInsertQuery(NormalizeValues(values));

            var connection = _context.Database.GetDbConnection();
            await connection.OpenAsync();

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

                var newId = await command.ExecuteScalarAsync();
                return Created($"/api/v1/data/{entity}/{newId}", new { id = newId });
            }
        }
        catch (ExpressionCompilationException ex)
        {
            // A bad filter, sort, or field list is a client error, not a server fault.
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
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

            var queryBuilder = new QueryBuilder(entityDef, entityDef.Fields.ToList());
            var (rowPredicate, _) = _permissionService.BuildRowPredicate(
                access, PermissionType.Write, userId.Value, entityDef.Fields, queryBuilder.Parameters);
            queryBuilder.PermissionPredicate(rowPredicate);

            var (sql, parameters) = queryBuilder.BuildUpdateQuery(id, NormalizeValues(values));

            var connection = _context.Database.GetDbConnection();
            await connection.OpenAsync();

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

                await command.ExecuteNonQueryAsync();
                return Ok(new { id, updated = true });
            }
        }
        catch (ExpressionCompilationException ex)
        {
            // A bad filter, sort, or field list is a client error, not a server fault.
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

            var deleteFields = await _context.FieldDefinitions
                .Where(f => f.EntityDefinitionId == entityDef.Id)
                .ToListAsync();

            var queryBuilder = new QueryBuilder(entityDef, deleteFields);
            var (rowPredicate, _) = _permissionService.BuildRowPredicate(
                access, PermissionType.Delete, userId.Value, deleteFields, queryBuilder.Parameters);
            queryBuilder.PermissionPredicate(rowPredicate);

            var (sql, parameters) = queryBuilder.BuildDeleteQuery(id);

            var connection = _context.Database.GetDbConnection();
            await connection.OpenAsync();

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
            return StatusCode(500, new { error = ex.Message });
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
}
