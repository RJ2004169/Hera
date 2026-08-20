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

    /// <summary>
    /// Places a newly added field onto the entity's default form, appending it to the last
    /// section.
    ///
    /// Without this a field added through the admin API exists in the schema, validates, and
    /// stores data — but never renders, because the layout was generated before it and the
    /// renderer only draws what the layout places. Metadata and layout have to move together
    /// or one of them is quietly wrong.
    /// </summary>
    public async Task AddFieldToDefaultLayoutAsync(Guid entityDefinitionId, Guid fieldDefinitionId)
    {
        var layout = await _context.FormLayouts
            .Include(l => l.Sections)
            .FirstOrDefaultAsync(l =>
                l.EntityDefinitionId == entityDefinitionId && l.ViewType == ViewType.Form);

        if (layout == null) return;

        var section = layout.Sections.OrderByDescending(s => s.SortOrder).FirstOrDefault();
        if (section == null)
        {
            section = new FormSection
            {
                Id = Guid.NewGuid(),
                FormLayoutId = layout.Id,
                Label = "Details",
                ColumnCount = 1,
                SortOrder = 1
            };
            _context.FormSections.Add(section);
            await _context.SaveChangesAsync();
        }

        var nextOrder = await _context.FormSectionFields
            .Where(f => f.FormSectionId == section.Id)
            .Select(f => (int?)f.SortOrder)
            .MaxAsync() ?? 0;

        _context.FormSectionFields.Add(new FormSectionField
        {
            Id = Guid.NewGuid(),
            FormSectionId = section.Id,
            FieldDefinitionId = fieldDefinitionId,
            ColumnSpan = 1,
            SortOrder = nextOrder + 1
        });

        // The layout is cached against its own version, independently of the data schema.
        layout.Version += 1;
        layout.ModifiedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();
    }
}
