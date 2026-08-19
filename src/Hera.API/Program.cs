using Hera.Infrastructure;
using Hera.Infrastructure.Services;
using Hera.Core.Auth;
using Hera.Core.Metadata;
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
builder.Services.AddControllers();
builder.Services.AddHeraOpenIddict();
builder.Services.AddScoped<TableGenerationService>();

var app = builder.Build();

// Seed initial data
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<HeraDbContext>();
    var tableGenService = scope.ServiceProvider.GetRequiredService<TableGenerationService>();
    await dbContext.Database.MigrateAsync();
    await SeedInitialData(dbContext, tableGenService);
}

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.MapControllers();

// Health check endpoint
app.MapGet("/health", () => Results.Ok(new { status = "ok" }))
    .WithName("Health")
    .WithOpenApi();

app.Run();

// Seed function
async Task SeedInitialData(HeraDbContext context, TableGenerationService tableGenService)
{
    var rolesExist = await context.Roles.AnyAsync();
    var modulesExist = await context.Modules.AnyAsync();

    if (rolesExist && modulesExist)
        return; // Already fully seeded

    // Create default roles (if not already done)
    if (!rolesExist)
    {
        var adminRole = new Role { Id = Guid.NewGuid(), Name = "Admin", IsSystem = true };
        var userRole = new Role { Id = Guid.NewGuid(), Name = "User", IsSystem = true };

        context.Roles.Add(adminRole);
        context.Roles.Add(userRole);
        await context.SaveChangesAsync();

        // Create test admin user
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

        // Assign admin role
        var adminRoleId = context.Roles.First(r => r.Name == "Admin").Id;
        context.UserRoles.Add(new UserRole { UserId = adminUser.Id, RoleId = adminRoleId });
        await context.SaveChangesAsync();
    }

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

    // Generate the table
    await tableGenService.CreateTableAsync(contactEntity);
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
