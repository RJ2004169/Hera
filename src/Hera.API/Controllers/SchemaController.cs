using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Hera.Infrastructure;
using Hera.Core.Metadata;
using Hera.Core.Expressions;
using Microsoft.AspNetCore.Authorization;
using Hera.Core.Permissions;
using Hera.Infrastructure.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Hera.API.Controllers;

[ApiController]
[Route("api/meta/{entity}")]
[Authorize]
public class SchemaController : ControllerBase
{
    private readonly HeraDbContext _context;
    private readonly IPermissionService _permissionService;

    public SchemaController(HeraDbContext context, IPermissionService permissionService)
    {
        _context = context;
        _permissionService = permissionService;
    }

    private Guid? GetUserId()
    {
        var subject = User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                      ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        return Guid.TryParse(subject, out var userId) ? userId : null;
    }

    /// <summary>
    /// GET /api/meta/{entity}
    /// Returns the data schema (field definitions) for an entity.
    /// Cacheable client-side, keyed by version.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetDataSchema(string entity)
    {
        var userId = GetUserId();
        if (userId == null)
        {
            return Unauthorized(new { error = "User ID not found in token" });
        }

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
            return StatusCode(403, new { error = "Access denied" });
        }

        var readable = access.AllowedFields(PermissionType.Read);
        var writable = access.Allows(PermissionType.Write)
            ? access.AllowedFields(PermissionType.Write)
            : EmptyFieldSet;

        // Fields the caller cannot read are left out entirely rather than returned as
        // "hidden". Naming them would confirm they exist, which the renderer has no use for.
        var visible = entityDef.Fields
            .Where(f => readable == null || readable.Contains(f.FieldName))
            .OrderBy(f => f.SortOrder)
            .ToList();

        // A Table field's child columns are carried inline rather than behind another
        // round trip: a grid cannot render a single row without knowing its columns.
        var childEntities = new Dictionary<string, EntityDefinition>();
        foreach (var tableField in visible.Where(f => f.FieldType == FieldType.Table))
        {
            if (string.IsNullOrWhiteSpace(tableField.Options)) continue;

            var child = await _context.EntityDefinitions
                .Include(e => e.Fields)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Name == tableField.Options);

            if (child != null)
            {
                childEntities[tableField.Options] = child;
            }
        }

        var fields = visible
            .Select(f => BuildFieldSchema(
                f,
                writable == null || writable.Contains(f.FieldName) ? "write" : "read",
                childEntities))
            .ToList();

        return Ok(new
        {
            entity = entityDef.Name,
            label = entityDef.Label,
            version = entityDef.Version,
            isSubmittable = entityDef.IsSubmittable,
            isTree = entityDef.IsTree,
            // Which field identifies a record when it is referenced from elsewhere. Null
            // means the client falls back to guessing.
            displayField = entityDef.DisplayField,
            fields
        });
    }

    /// <summary>
    /// GET /api/meta/{entity}/layout/{viewType}
    /// Returns the UI schema (form sections/fields) for an entity's view.
    /// Cacheable client-side, versioned independently from data schema.
    /// </summary>
    [HttpGet("layout/{viewType}")]
    public async Task<IActionResult> GetLayout(string entity, string viewType)
    {
        if (!Enum.TryParse<ViewType>(viewType, true, out var parsedViewType))
        {
            return BadRequest(new { error = $"Invalid viewType '{viewType}'. Expected: Form, QuickEntry, Mobile" });
        }

        var entityDef = await _context.EntityDefinitions
            .FirstOrDefaultAsync(e => e.Name == entity);

        if (entityDef == null)
        {
            return NotFound(new { error = $"Entity '{entity}' not found" });
        }

        var layout = await _context.FormLayouts
            .Include(fl => fl.Sections)
                .ThenInclude(s => s.Fields)
                    .ThenInclude(sf => sf.FieldDefinition)
            .FirstOrDefaultAsync(fl => fl.EntityDefinitionId == entityDef.Id && fl.ViewType == parsedViewType);

        if (layout == null)
        {
            return NotFound(new { error = $"No '{viewType}' layout found for entity '{entity}'" });
        }

        var sections = layout.Sections
            .OrderBy(s => s.SortOrder)
            .Select(s => new
            {
                label = s.Label,
                columns = s.ColumnCount,
                collapsed = s.Collapsed,
                fields = s.Fields
                    .OrderBy(f => f.SortOrder)
                    .Select(f => new
                    {
                        fieldname = f.FieldDefinition.FieldName,
                        span = f.ColumnSpan,
                        widget = f.Widget
                    })
            });

        return Ok(new
        {
            entity = entityDef.Name,
            viewType = layout.ViewType.ToString(),
            version = layout.Version,
            sections
        });
    }

    /// <summary>An entity-level grant the caller lacks means no field is writable.</summary>
    private static readonly IReadOnlySet<string> EmptyFieldSet = new HashSet<string>();

    private object BuildFieldSchema(
        FieldDefinition f,
        string access,
        IReadOnlyDictionary<string, EntityDefinition> childEntities)
    {
        var schema = new Dictionary<string, object?>
        {
            ["fieldname"] = f.FieldName,
            ["label"] = f.Label,
            ["fieldType"] = f.FieldType.ToString(),
            ["required"] = f.IsRequired,
            // Read-only by declaration, or read-only because permissions say so.
            ["readOnly"] = f.IsReadOnly || access == "read",
            ["access"] = access
        };

        if (f.DefaultValue != null) schema["default"] = f.DefaultValue;
        if (f.Precision.HasValue) schema["precision"] = f.Precision.Value;

        // Declared rather than inferred from the field's name, so the client and the server
        // agree on which fields are emails instead of both guessing separately.
        if (f.Format != FieldFormat.None) schema["format"] = f.Format.ToString();

        // Link fields store the linked entity name in Options
        if (f.FieldType == FieldType.Link && f.Options != null)
            schema["linkEntity"] = f.Options;

        // Table fields use the same slot for the child entity they own.
        if (f.FieldType == FieldType.Table && f.Options != null)
        {
            schema["childEntity"] = f.Options;
            schema["childFields"] = childEntities.TryGetValue(f.Options, out var child)
                ? child.Fields
                    .Where(cf => cf.FieldType != FieldType.Table) // one level only
                    .OrderBy(cf => cf.SortOrder)
                    .Select(cf => BuildChildFieldSchema(cf))
                    .ToList()
                : new List<object>();
        }

        // Select fields store comma-separated choices in Options
        if (f.FieldType == FieldType.Select && f.Options != null)
            schema["options"] = f.Options.Split(',').Select(o => o.Trim()).ToList();

        // Rules ship as a parsed tree alongside the source text. The client evaluates the
        // tree, so there is no second parser to keep in step with this one; the text is kept
        // for display and for round-tripping in an editor.
        if (f.DependsOn != null)
            schema["dependsOn"] = new
            {
                kind = "simple",
                expr = f.DependsOn,
                ast = ExpressionNode.TryFrom(f.DependsOn)
            };

        if (f.ValidationExpression != null)
            schema["validation"] = new
            {
                kind = "simple",
                expr = f.ValidationExpression,
                ast = ExpressionNode.TryFrom(f.ValidationExpression)
            };

        return schema;
    }

    /// <summary>
    /// The column definition for one child-grid column. Deliberately flatter than the
    /// parent shape — nested Table fields are not supported, so this never recurses.
    /// </summary>
    private static object BuildChildFieldSchema(FieldDefinition f)
    {
        var schema = new Dictionary<string, object?>
        {
            ["fieldname"] = f.FieldName,
            ["label"] = f.Label,
            ["fieldType"] = f.FieldType.ToString(),
            ["required"] = f.IsRequired,
            ["readOnly"] = f.IsReadOnly
        };

        if (f.Precision.HasValue) schema["precision"] = f.Precision.Value;
        if (f.DefaultValue != null) schema["default"] = f.DefaultValue;
        if (f.Format != FieldFormat.None) schema["format"] = f.Format.ToString();

        if (f.FieldType == FieldType.Link && f.Options != null)
            schema["linkEntity"] = f.Options;

        if (f.FieldType == FieldType.Select && f.Options != null)
            schema["options"] = f.Options.Split(',').Select(o => o.Trim()).ToList();

        return schema;
    }
}
