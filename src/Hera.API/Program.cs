using Hera.Infrastructure;
using Hera.Core.Auth;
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

var app = builder.Build();

// Seed initial data
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<HeraDbContext>();
    await dbContext.Database.MigrateAsync();
    await SeedInitialData(dbContext);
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
async Task SeedInitialData(HeraDbContext context)
{
    if (await context.Roles.AnyAsync())
        return; // Already seeded

    // Create default roles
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
    context.UserRoles.Add(new UserRole { UserId = adminUser.Id, RoleId = adminRole.Id });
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
