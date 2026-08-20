using Microsoft.EntityFrameworkCore;
using Hera.Core.Metadata;

namespace Hera.Infrastructure.Services;

public class FormLayoutService
{
    private readonly HeraDbContext _context;

    public FormLayoutService(HeraDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Generates a default single-section Form layout containing all fields
    /// in FieldDefinition.SortOrder, so a newly created entity is immediately usable.
    /// </summary>
    public async Task<FormLayout> CreateDefaultLayoutAsync(EntityDefinition entity)
    {
        var fields = await _context.FieldDefinitions
            .Where(f => f.EntityDefinitionId == entity.Id)
            .OrderBy(f => f.SortOrder)
            .ToListAsync();

        var layout = new FormLayout
        {
            Id = Guid.NewGuid(),
            EntityDefinitionId = entity.Id,
            ViewType = ViewType.Form,
            Version = 1,
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow
        };
        _context.FormLayouts.Add(layout);
        await _context.SaveChangesAsync();

        var section = new FormSection
        {
            Id = Guid.NewGuid(),
            FormLayoutId = layout.Id,
            Label = "Details",
            ColumnCount = 1,
            Collapsed = false,
            SortOrder = 1
        };
        _context.FormSections.Add(section);
        await _context.SaveChangesAsync();

        var sortOrder = 1;
        foreach (var field in fields)
        {
            _context.FormSectionFields.Add(new FormSectionField
            {
                Id = Guid.NewGuid(),
                FormSectionId = section.Id,
                FieldDefinitionId = field.Id,
                ColumnSpan = 1,
                SortOrder = sortOrder++
            });
        }
        await _context.SaveChangesAsync();

        return layout;
    }
}
