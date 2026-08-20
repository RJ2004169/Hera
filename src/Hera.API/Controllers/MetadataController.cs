using Microsoft.AspNetCore.Mvc;
using Hera.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;

namespace Hera.API.Controllers;

[ApiController]
[Route("[controller]")]
[Authorize]
public class MetadataController : ControllerBase
{
    private readonly HeraDbContext _context;

    public MetadataController(HeraDbContext context)
    {
        _context = context;
    }

    [HttpGet("entities")]
    public async Task<IActionResult> GetEntities()
    {
        var entities = await _context.EntityDefinitions
            .Include(e => e.Module)
            .Include(e => e.Fields)
            .ToListAsync();

        return Ok(new
        {
            count = entities.Count,
            entities = entities.Select(e => new
            {
                e.Id,
                e.Name,
                e.Label,
                e.TableName,
                module = e.Module?.Name,
                fieldCount = e.Fields.Count,
                fields = e.Fields.Select(f => new
                {
                    f.FieldName,
                    f.Label,
                    f.FieldType,
                    f.StorageMode
                })
            })
        });
    }

    [HttpGet("tables")]
    public async Task<IActionResult> GetTables()
    {
        try
        {
            var connection = _context.Database.GetDbConnection();
            await connection.OpenAsync();

            using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
                    SELECT table_name
                    FROM information_schema.tables
                    WHERE table_schema = 'public'
                    AND table_name LIKE 'ent_%'
                    ORDER BY table_name;
                ";

                using (var reader = await command.ExecuteReaderAsync())
                {
                    var tables = new List<string>();
                    while (await reader.ReadAsync())
                    {
                        tables.Add(reader.GetString(0));
                    }

                    return Ok(new { tables });
                }
            }
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = ex.Message });
        }
    }
}
