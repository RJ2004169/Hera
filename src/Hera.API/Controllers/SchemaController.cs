using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Hera.Infrastructure;
using Hera.Core.Metadata;

namespace Hera.API.Controllers;

[ApiController]
[Route("api/meta/{entity}")]
public class SchemaController : ControllerBase
{
    private readonly HeraDbContext _context;

    public SchemaController(HeraDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// GET /api/meta/{entity}
    /// Returns the data schema (field definitions) for an entity.
    /// Cacheable client-side, keyed by version.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetDataSchema(string entity)
    {
        var entityDef = await _context.EntityDefinitions
            .Include(e => e.Fields)
            .FirstOrDefaultAsync(e => e.Name == entity);

        if (entityDef == null)
        {
            return NotFound(new { error = $"Entity '{entity}' not found" });
        }

        var fields = entityDef.Fields
            .OrderBy(f => f.SortOrder)
            .Select(f => BuildFieldSchema(f))
            .ToList();

        return Ok(new
        {
            entity = entityDef.Name,
            label = entityDef.Label,
            version = entityDef.Version,
            isSubmittable = entityDef.IsSubmittable,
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

    private object BuildFieldSchema(FieldDefinition f)
    {
        var schema = new Dictionary<string, object?>
        {
            ["fieldname"] = f.FieldName,
            ["label"] = f.Label,
            ["fieldType"] = f.FieldType.ToString(),
            ["required"] = f.IsRequired,
            ["readOnly"] = f.IsReadOnly
        };

        if (f.DefaultValue != null) schema["default"] = f.DefaultValue;
        if (f.Precision.HasValue) schema["precision"] = f.Precision.Value;

        // Link fields store the linked entity name in Options
        if (f.FieldType == FieldType.Link && f.Options != null)
            schema["linkEntity"] = f.Options;

        // Select fields store comma-separated choices in Options
        if (f.FieldType == FieldType.Select && f.Options != null)
            schema["options"] = f.Options.Split(',').Select(o => o.Trim()).ToList();

        if (f.DependsOn != null)
            schema["dependsOn"] = new { kind = "simple", expr = f.DependsOn };

        if (f.ValidationExpression != null)
            schema["validation"] = new { kind = "simple", expr = f.ValidationExpression };

        return schema;
    }
}
