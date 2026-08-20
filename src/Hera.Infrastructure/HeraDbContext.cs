using Microsoft.EntityFrameworkCore;
using Hera.Core.Auth;
using Hera.Core.Metadata;
using Hera.Core.Permissions;

namespace Hera.Infrastructure;

public class HeraDbContext : DbContext
{
    public HeraDbContext(DbContextOptions<HeraDbContext> options) : base(options)
    {
    }

    // Auth
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();

    // Metadata
    public DbSet<Module> Modules => Set<Module>();
    public DbSet<EntityDefinition> EntityDefinitions => Set<EntityDefinition>();
    public DbSet<FieldDefinition> FieldDefinitions => Set<FieldDefinition>();

    // Permissions
    public DbSet<PermissionRule> PermissionRules => Set<PermissionRule>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ConfigureAuth(modelBuilder);
        ConfigureMetadata(modelBuilder);
        ConfigurePermissions(modelBuilder);
    }

    private static void ConfigureAuth(ModelBuilder modelBuilder)
    {
        // User
        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Email).IsUnique();
            entity.Property(e => e.Email).IsRequired().HasMaxLength(256);
            entity.Property(e => e.PasswordHash).IsRequired();
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.ModifiedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        });

        // Role
        modelBuilder.Entity<Role>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Name).IsUnique();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(128);
            entity.Property(e => e.IsSystem).HasDefaultValue(false);
        });

        // UserRole (Junction table)
        modelBuilder.Entity<UserRole>(entity =>
        {
            entity.HasKey(e => new { e.UserId, e.RoleId });
            entity.HasOne(e => e.User)
                .WithMany(u => u.UserRoles)
                .HasForeignKey(e => e.UserId);
            entity.HasOne(e => e.Role)
                .WithMany()
                .HasForeignKey(e => e.RoleId);
        });
    }

    private static void ConfigureMetadata(ModelBuilder modelBuilder)
    {
        // Module
        modelBuilder.Entity<Module>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Name).IsUnique();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(128);
            entity.Property(e => e.Label).IsRequired().HasMaxLength(256);
            entity.Property(e => e.SortOrder).HasDefaultValue(0);
        });

        // EntityDefinition
        modelBuilder.Entity<EntityDefinition>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Name).IsUnique();
            entity.HasIndex(e => e.TableName).IsUnique();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(128);
            entity.Property(e => e.Label).IsRequired().HasMaxLength(256);
            entity.Property(e => e.TableName).IsRequired().HasMaxLength(128);
            entity.Property(e => e.NamingRule).HasMaxLength(128);
            entity.Property(e => e.Version).HasDefaultValue(1);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.ModifiedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasOne(e => e.Module)
                .WithMany(m => m.Entities)
                .HasForeignKey(e => e.ModuleId);
        });

        // FieldDefinition
        modelBuilder.Entity<FieldDefinition>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.FieldName).IsRequired().HasMaxLength(128);
            entity.Property(e => e.Label).IsRequired().HasMaxLength(256);
            entity.Property(e => e.Options).HasMaxLength(1000);
            entity.Property(e => e.DependsOn).HasMaxLength(1000);
            entity.Property(e => e.ValidationExpression).HasMaxLength(1000);
            entity.Property(e => e.DefaultValue).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasOne(e => e.EntityDefinition)
                .WithMany(ed => ed.Fields)
                .HasForeignKey(e => e.EntityDefinitionId);
        });
    }

    private static void ConfigurePermissions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PermissionRule>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.RoleId, e.EntityDefinitionId, e.PermissionType }).IsUnique();
            entity.Property(e => e.PermissionType).IsRequired();
            entity.Property(e => e.GrantLevel).HasDefaultValue(GrantLevel.All);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.ModifiedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasOne(e => e.Role)
                .WithMany()
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
