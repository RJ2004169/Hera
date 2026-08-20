using Hera.Infrastructure;
using Hera.Infrastructure.Services;
using Hera.Core.Auth;
using Hera.Core.Metadata;
using Hera.Core.Permissions;
using Hera.Auth;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

var builder = WebApplication.CreateBuilder(args);

// Register DbContext with Postgres connection
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=hera_db;Username=hera_user;Password=hera_password_dev;";
builder.Services.AddDbContext<HeraDbContext>(options =>
    options.UseNpgsql(connectionString)
);

// Add services
builder.Services.AddOpenApi();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo { Title = "Hera API", Version = "v1" });

    var bearerScheme = new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "Paste 'Bearer <token>' (including the word Bearer) from /auth/login. This field sends exactly what you type as the raw header."
    };
    options.AddSecurityDefinition("Bearer", bearerScheme);
    options.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        { bearerScheme, Array.Empty<string>() }
    });
});
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        // Accept and emit enums as their names. Numeric enum values in an API are a
        // readability and versioning trap: "Data" survives a reordering of the enum,
        // 0 does not.
        options.JsonSerializerOptions.Converters.Add(
            new System.Text.Json.Serialization.JsonStringEnumConverter());
    });
builder.Services.AddHeraAuth();
builder.Services.AddScoped<TableGenerationService>();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<ISecurityVersionProvider, SecurityVersionProvider>();
builder.Services.AddScoped<IPermissionService, PermissionService>();
builder.Services.AddScoped<FormLayoutService>();
builder.Services.AddScoped<ChildTableService>();
builder.Services.AddScoped<RecordValidator>();
builder.Services.AddScoped<WorkflowService>();
builder.Services.AddScoped<MetadataService>();
builder.Services.AddScoped<TreeService>();
builder.Services.AddScoped<Hera.Infrastructure.Modules.AccountingModule>();
builder.Services.AddScoped<Hera.Infrastructure.Modules.GlPostingService>();

builder.Services.AddCors(options =>
{
    options.AddPolicy("HeraWebDev", policy =>
    {
        policy.WithOrigins("http://localhost:5173")
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

var app = builder.Build();

// Seed initial data
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<HeraDbContext>();
    var tableGenService = scope.ServiceProvider.GetRequiredService<TableGenerationService>();
    var formLayoutService = scope.ServiceProvider.GetRequiredService<FormLayoutService>();
    var workflowService = scope.ServiceProvider.GetRequiredService<WorkflowService>();
    await dbContext.Database.MigrateAsync();
    await SeedInitialData(dbContext, tableGenService, formLayoutService, workflowService);

    // Accounting defines itself through MetadataService, exactly as the admin UI would.
    // Installing it here rather than seeding tables directly is what keeps the claim honest.
    var accounting = scope.ServiceProvider
        .GetRequiredService<Hera.Infrastructure.Modules.AccountingModule>();
    await accounting.InstallAsync();

    await GrantAccountingPermissions(dbContext);
}

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Hera API v1");
        options.RoutePrefix = "swagger";
    });
}

app.UseHttpsRedirection();
app.UseCors("HeraWebDev");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Health check endpoint
app.MapGet("/health", () => Results.Ok(new { status = "ok" }))
    .WithName("Health")
    .WithOpenApi();

app.Run();

// Seed function
async Task SeedInitialData(HeraDbContext context, TableGenerationService tableGenService, FormLayoutService formLayoutService, WorkflowService workflowService)
{
    // Create roles if they don't exist (individually, not as a group)
    var adminRoleExists = await context.Roles.AnyAsync(r => r.Name == "Admin");
    var userRoleExists = await context.Roles.AnyAsync(r => r.Name == "User");
    var guestRoleExists = await context.Roles.AnyAsync(r => r.Name == "Guest");

    if (!adminRoleExists)
    {
        context.Roles.Add(new Role { Id = Guid.NewGuid(), Name = "Admin", IsSystem = true });
        await context.SaveChangesAsync();
    }

    if (!userRoleExists)
    {
        context.Roles.Add(new Role { Id = Guid.NewGuid(), Name = "User", IsSystem = true });
        await context.SaveChangesAsync();
    }

    if (!guestRoleExists)
    {
        context.Roles.Add(new Role { Id = Guid.NewGuid(), Name = "Guest", IsSystem = true });
        await context.SaveChangesAsync();
    }

    // Create users if they don't exist (individually, not as a group)
    var adminUserExists = await context.Users.AnyAsync(u => u.Email == "admin@hera.local");
    var testUserExists = await context.Users.AnyAsync(u => u.Email == "user@hera.local");
    var guestUserExists = await context.Users.AnyAsync(u => u.Email == "guest@hera.local");

    var adminRoleId = (await context.Roles.FirstAsync(r => r.Name == "Admin")).Id;
    var userRoleId = (await context.Roles.FirstAsync(r => r.Name == "User")).Id;
    var guestRoleId = (await context.Roles.FirstAsync(r => r.Name == "Guest")).Id;

    if (!adminUserExists)
    {
        var adminUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "admin@hera.local",
            PasswordHash = HashPassword("admin123"),
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow
        };
        context.Users.Add(adminUser);
        await context.SaveChangesAsync();
        context.UserRoles.Add(new UserRole { UserId = adminUser.Id, RoleId = adminRoleId });
        await context.SaveChangesAsync();
    }

    if (!testUserExists)
    {
        var testUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "user@hera.local",
            PasswordHash = HashPassword("user123"),
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow
        };
        context.Users.Add(testUser);
        await context.SaveChangesAsync();
        context.UserRoles.Add(new UserRole { UserId = testUser.Id, RoleId = userRoleId });
        await context.SaveChangesAsync();
    }

    if (!guestUserExists)
    {
        var guestUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "guest@hera.local",
            PasswordHash = HashPassword("guest123"),
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            ModifiedAt = DateTime.UtcNow
        };
        context.Users.Add(guestUser);
        await context.SaveChangesAsync();
        context.UserRoles.Add(new UserRole { UserId = guestUser.Id, RoleId = guestRoleId });
        await context.SaveChangesAsync();
    }

    var modulesExist = await context.Modules.AnyAsync();
    if (modulesExist)
        return; // Rest of seeding already done

    // Create test module
    var testModule = new Module
    {
        Id = Guid.NewGuid(),
        Name = "test",
        Label = "Test Module",
        SortOrder = 1
    };
    context.Modules.Add(testModule);
    await context.SaveChangesAsync();

    // Create test entity: Contact
    var contactEntity = new EntityDefinition
    {
        Id = Guid.NewGuid(),
        Name = "contact",
        Label = "Contact",
        ModuleId = testModule.Id,
        TableName = "ent_contact",
        IsCustom = false,
        IsChildTable = false,
        IsSubmittable = false,
        IsTree = false,
        TrackChanges = false,
        CreatedAt = DateTime.UtcNow,
        ModifiedAt = DateTime.UtcNow
    };
    context.EntityDefinitions.Add(contactEntity);
    await context.SaveChangesAsync();
    // Set after the fields exist, since it names one of them.

    // Create fields for Contact
    var contactFields = new[]
    {
        new FieldDefinition
        {
            Id = Guid.NewGuid(),
            EntityDefinitionId = contactEntity.Id,
            FieldName = "first_name",
            Label = "First Name",
            FieldType = FieldType.Text,
            StorageMode = StorageMode.Column,
            IsRequired = true,
            InListView = true,
            SortOrder = 1,
            CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(),
            EntityDefinitionId = contactEntity.Id,
            FieldName = "last_name",
            Label = "Last Name",
            FieldType = FieldType.Text,
            StorageMode = StorageMode.Column,
            IsRequired = true,
            InListView = true,
            SortOrder = 2,
            CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(),
            EntityDefinitionId = contactEntity.Id,
            FieldName = "email",
            Label = "Email",
            FieldType = FieldType.Data,
            StorageMode = StorageMode.Column,
            // Declared, not guessed from the field being called "email".
            Format = FieldFormat.Email,
            IsRequired = false,
            IsUnique = true,
            InListView = true,
            SortOrder = 3,
            CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(),
            EntityDefinitionId = contactEntity.Id,
            FieldName = "phone",
            Label = "Phone",
            FieldType = FieldType.Data,
            StorageMode = StorageMode.JsonbKey,
            IsRequired = false,
            SortOrder = 4,
            CreatedAt = DateTime.UtcNow
        }
    };

    foreach (var field in contactFields)
    {
        context.FieldDefinitions.Add(field);
    }
    await context.SaveChangesAsync();

    contactEntity.DisplayField = "first_name";
    await context.SaveChangesAsync();

    // Generate the table
    await tableGenService.CreateTableAsync(contactEntity);

    // Generate default form layout
    await formLayoutService.CreateDefaultLayoutAsync(contactEntity);

    // ---------------------------------------------------------------------------
    // A deliberately harder entity than Contact, to exercise the parts of the
    // metadata model that a flat entity never touches: a Link to another entity,
    // a child table with its own rows, and Currency precision.
    //
    // Child entity first — the parent's Table field refers to it by name.
    // ---------------------------------------------------------------------------
    var invoiceItemEntity = new EntityDefinition
    {
        Id = Guid.NewGuid(),
        Name = "invoice_item",
        Label = "Invoice Item",
        ModuleId = testModule.Id,
        TableName = "ent_invoice_item",
        IsChildTable = true,
        CreatedAt = DateTime.UtcNow,
        ModifiedAt = DateTime.UtcNow
    };
    context.EntityDefinitions.Add(invoiceItemEntity);
    await context.SaveChangesAsync();

    var invoiceItemFields = new[]
    {
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceItemEntity.Id,
            FieldName = "description", Label = "Description",
            FieldType = FieldType.Data, StorageMode = StorageMode.Column,
            IsRequired = true, InListView = true, SortOrder = 1, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceItemEntity.Id,
            FieldName = "quantity", Label = "Quantity",
            FieldType = FieldType.Float, StorageMode = StorageMode.Column,
            ValidationExpression = "quantity > 0",
            IsRequired = true, InListView = true, SortOrder = 2, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceItemEntity.Id,
            FieldName = "rate", Label = "Rate",
            FieldType = FieldType.Currency, StorageMode = StorageMode.Column,
            Precision = 2, IsRequired = true, InListView = true, SortOrder = 3,
            CreatedAt = DateTime.UtcNow
        }
    };
    context.FieldDefinitions.AddRange(invoiceItemFields);
    await context.SaveChangesAsync();
    await tableGenService.CreateTableAsync(invoiceItemEntity);

    var invoiceEntity = new EntityDefinition
    {
        Id = Guid.NewGuid(),
        Name = "invoice",
        Label = "Invoice",
        ModuleId = testModule.Id,
        TableName = "ent_invoice",
        IsSubmittable = true,
        CreatedAt = DateTime.UtcNow,
        ModifiedAt = DateTime.UtcNow
    };
    context.EntityDefinitions.Add(invoiceEntity);
    await context.SaveChangesAsync();

    var invoiceFields = new[]
    {
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceEntity.Id,
            FieldName = "reference", Label = "Reference",
            FieldType = FieldType.Data, StorageMode = StorageMode.Column,
            IsRequired = true, InListView = true, SortOrder = 1, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceEntity.Id,
            FieldName = "customer", Label = "Customer",
            FieldType = FieldType.Link, StorageMode = StorageMode.Column,
            Options = "contact", // Link target lives in Options
            IsRequired = true, InListView = true, SortOrder = 2, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceEntity.Id,
            FieldName = "invoice_date", Label = "Invoice Date",
            FieldType = FieldType.Date, StorageMode = StorageMode.Column,
            InListView = true, SortOrder = 3, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceEntity.Id,
            FieldName = "total", Label = "Total",
            FieldType = FieldType.Currency, StorageMode = StorageMode.Column,
            Precision = 2, InListView = true, SortOrder = 4, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceEntity.Id,
            FieldName = "discount_pct", Label = "Discount %",
            FieldType = FieldType.Float, StorageMode = StorageMode.Column,
            ValidationExpression = "discount_pct >= 0 and discount_pct <= 100",
            SortOrder = 5, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceEntity.Id,
            FieldName = "discount_reason", Label = "Discount Reason",
            FieldType = FieldType.Data, StorageMode = StorageMode.Column,
            // Only meaningful once a discount has been entered.
            DependsOn = "discount_pct > 0",
            SortOrder = 6, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = invoiceEntity.Id,
            FieldName = "items", Label = "Items",
            FieldType = FieldType.Table, StorageMode = StorageMode.Column,
            Options = "invoice_item", // Table target, same slot as Link
            // A rule on the Table field is how a parent asserts something about its own
            // rows. This is the shape a general ledger needs for debits == credits.
            ValidationExpression = "count(items) > 0",
            SortOrder = 7, CreatedAt = DateTime.UtcNow
        }
    };
    context.FieldDefinitions.AddRange(invoiceFields);
    await context.SaveChangesAsync();
    await tableGenService.CreateTableAsync(invoiceEntity);
    await formLayoutService.CreateDefaultLayoutAsync(invoiceEntity);
    await workflowService.CreateDefaultWorkflowAsync(invoiceEntity);

    // ---------------------------------------------------------------------------
    // A Chart of Accounts — the entity that forced IsTree. Groups contain groups
    // contain ledgers, and only the leaves hold money.
    // ---------------------------------------------------------------------------
    var accountEntity = new EntityDefinition
    {
        Id = Guid.NewGuid(),
        Name = "account",
        Label = "Account",
        ModuleId = testModule.Id,
        TableName = "ent_account",
        IsTree = true,
        DisplayField = "account_name",
        CreatedAt = DateTime.UtcNow,
        ModifiedAt = DateTime.UtcNow
    };
    context.EntityDefinitions.Add(accountEntity);
    await context.SaveChangesAsync();

    context.FieldDefinitions.AddRange(
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = accountEntity.Id,
            FieldName = "account_name", Label = "Account Name",
            FieldType = FieldType.Data, StorageMode = StorageMode.Column,
            IsRequired = true, InListView = true, SortOrder = 1, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = accountEntity.Id,
            FieldName = "account_type", Label = "Type",
            FieldType = FieldType.Select, StorageMode = StorageMode.Column,
            Options = "Asset, Liability, Equity, Revenue, Expense",
            IsRequired = true, InListView = true, SortOrder = 2, CreatedAt = DateTime.UtcNow
        },
        new FieldDefinition
        {
            Id = Guid.NewGuid(), EntityDefinitionId = accountEntity.Id,
            FieldName = "is_group", Label = "Is Group",
            FieldType = FieldType.Check, StorageMode = StorageMode.Column,
            // Groups organise; only non-groups may carry postings.
            InListView = true, SortOrder = 3, CreatedAt = DateTime.UtcNow
        });
    await context.SaveChangesAsync();
    await tableGenService.CreateTableAsync(accountEntity);
    await formLayoutService.CreateDefaultLayoutAsync(accountEntity);

    // Seed permissions (if not already done)
    var permissionsExist = await context.PermissionRules.AnyAsync();
    if (!permissionsExist)
    {
        // Use the role IDs we already fetched
        var contactEntityId = contactEntity.Id;

        // Admin: all permissions on all entities (null entity = all)
        var adminPerms = new[]
        {
            new PermissionRule { Id = Guid.NewGuid(), RoleId = adminRoleId, EntityDefinitionId = null, PermissionType = PermissionType.Read },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = adminRoleId, EntityDefinitionId = null, PermissionType = PermissionType.Write },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = adminRoleId, EntityDefinitionId = null, PermissionType = PermissionType.Create },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = adminRoleId, EntityDefinitionId = null, PermissionType = PermissionType.Delete },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = adminRoleId, EntityDefinitionId = null, PermissionType = PermissionType.Submit },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = adminRoleId, EntityDefinitionId = null, PermissionType = PermissionType.Cancel },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = adminRoleId, EntityDefinitionId = null, PermissionType = PermissionType.Amend },
            // Held across all entities, which is also what lets Admin define new ones.
            new PermissionRule { Id = Guid.NewGuid(), RoleId = adminRoleId, EntityDefinitionId = null, PermissionType = PermissionType.Administer },
        };

        // User: Read/Create/Write on contact only, no Delete/Submit
        var userPerms = new[]
        {
            new PermissionRule { Id = Guid.NewGuid(), RoleId = userRoleId, EntityDefinitionId = contactEntityId, PermissionType = PermissionType.Read },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = userRoleId, EntityDefinitionId = contactEntityId, PermissionType = PermissionType.Write },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = userRoleId, EntityDefinitionId = contactEntityId, PermissionType = PermissionType.Create },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = userRoleId, EntityDefinitionId = invoiceEntity.Id, PermissionType = PermissionType.Read },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = userRoleId, EntityDefinitionId = invoiceEntity.Id, PermissionType = PermissionType.Write },
            new PermissionRule { Id = Guid.NewGuid(), RoleId = userRoleId, EntityDefinitionId = invoiceEntity.Id, PermissionType = PermissionType.Create },
            // Submit but not Cancel: raising a document and withdrawing one are different
            // authorities, which is the reason they are separate permissions.
            new PermissionRule { Id = Guid.NewGuid(), RoleId = userRoleId, EntityDefinitionId = invoiceEntity.Id, PermissionType = PermissionType.Submit },
        };

        // Guest: read-only, and deliberately narrowed on both axes so the field-level and
        // row-level machinery has something to exercise.
        //
        // Field-level: because this role declares field rules, its grant narrows to exactly
        // those fields — Guest sees names but not email or phone.
        //
        // Row-level: a demo condition, not a realistic policy. A realistic ownership rule
        // (owner_id == current_user) needs an owner column on the entity, which is a schema
        // decision not yet made. The compiled-SQL path is the same either way.
        var firstNameField = contactFields.First(f => f.FieldName == "first_name");
        var lastNameField = contactFields.First(f => f.FieldName == "last_name");

        var guestPerms = new[]
        {
            new PermissionRule
            {
                Id = Guid.NewGuid(), RoleId = guestRoleId, EntityDefinitionId = contactEntityId,
                PermissionType = PermissionType.Read,
                ConditionExpression = "last_name == 'Test'"
            },
            new PermissionRule
            {
                Id = Guid.NewGuid(), RoleId = guestRoleId, EntityDefinitionId = contactEntityId,
                FieldDefinitionId = firstNameField.Id, PermissionType = PermissionType.Read
            },
            new PermissionRule
            {
                Id = Guid.NewGuid(), RoleId = guestRoleId, EntityDefinitionId = contactEntityId,
                FieldDefinitionId = lastNameField.Id, PermissionType = PermissionType.Read
            },
        };

        foreach (var perm in adminPerms.Concat(userPerms).Concat(guestPerms))
        {
            context.PermissionRules.Add(perm);
        }
        await context.SaveChangesAsync();
    }
}

/// <summary>
/// Admin already holds every permission across all entities, so it needs nothing here. The
/// User role gets day-to-day ledger work: read, create, and submit entries, but not cancel
/// them and not redefine the chart.
/// </summary>
async Task GrantAccountingPermissions(HeraDbContext context)
{
    var userRole = await context.Roles.FirstOrDefaultAsync(r => r.Name == "User");
    if (userRole == null) return;

    var entities = await context.EntityDefinitions
        .Where(e => e.Name == "gl_entry" || e.Name == "gl_account" || e.Name == "fiscal_period")
        .ToListAsync();

    foreach (var entity in entities)
    {
        var wanted = entity.Name == "gl_entry"
            ? new[] { PermissionType.Read, PermissionType.Write, PermissionType.Create, PermissionType.Submit }
            : new[] { PermissionType.Read };

        foreach (var permission in wanted)
        {
            var exists = await context.PermissionRules.AnyAsync(r =>
                r.RoleId == userRole.Id
                && r.EntityDefinitionId == entity.Id
                && r.FieldDefinitionId == null
                && r.PermissionType == permission);

            if (exists) continue;

            context.PermissionRules.Add(new PermissionRule
            {
                Id = Guid.NewGuid(),
                RoleId = userRole.Id,
                EntityDefinitionId = entity.Id,
                PermissionType = permission,
                CreatedAt = DateTime.UtcNow,
                ModifiedAt = DateTime.UtcNow
            });
        }
    }

    await context.SaveChangesAsync();
}

string HashPassword(string password)
{
    var salt = new byte[16];
    using (var rng = RandomNumberGenerator.Create())
    {
        rng.GetBytes(salt);
    }
    using (var rfc2898DeriveBytes = new Rfc2898DeriveBytes(password, salt, 10000, HashAlgorithmName.SHA256))
    {
        var hash = Convert.ToBase64String(rfc2898DeriveBytes.GetBytes(20));
        return Convert.ToBase64String(salt) + ":" + hash;
    }
}
