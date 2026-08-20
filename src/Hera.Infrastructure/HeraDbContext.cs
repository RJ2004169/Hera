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
    public DbSet<SecurityVersion> SecurityVersions => Set<SecurityVersion>();

    // Workflow
    public DbSet<WorkflowState> WorkflowStates => Set<WorkflowState>();
    public DbSet<WorkflowTransition> WorkflowTransitions => Set<WorkflowTransition>();

    // Form Layout
    public DbSet<FormLayout> FormLayouts => Set<FormLayout>();
    public DbSet<FormSection> FormSections => Set<FormSection>();
    public DbSet<FormSectionField> FormSectionFields => Set<FormSectionField>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ConfigureAuth(modelBuilder);
        ConfigureMetadata(modelBuilder);
        ConfigurePermissions(modelBuilder);
        ConfigureFormLayout(modelBuilder);
        ConfigureWorkflow(modelBuilder);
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
            entity.Property(e => e.DisplayField).HasMaxLength(128);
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
            entity.HasIndex(e => new { e.RoleId, e.EntityDefinitionId, e.FieldDefinitionId, e.PermissionType })
                .IsUnique();
            entity.Property(e => e.PermissionType).IsRequired();
            entity.Property(e => e.ConditionExpression).HasMaxLength(1000);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.ModifiedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasOne(e => e.Role)
                .WithMany()
                .HasForeignKey(e => e.RoleId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.FieldDefinition)
                .WithMany()
                .HasForeignKey(e => e.FieldDefinitionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SecurityVersion>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Version).IsConcurrencyToken();
            entity.Property(e => e.ModifiedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
        });
    }

    private static void ConfigureWorkflow(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WorkflowState>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.EntityDefinitionId, e.Name }).IsUnique();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(50);
            entity.HasOne(e => e.EntityDefinition)
                .WithMany()
                .HasForeignKey(e => e.EntityDefinitionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WorkflowTransition>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.EntityDefinitionId, e.Action, e.FromStateId }).IsUnique();
            entity.Property(e => e.Action).IsRequired().HasMaxLength(50);
            entity.HasOne(e => e.EntityDefinition)
                .WithMany()
                .HasForeignKey(e => e.EntityDefinitionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.FromState)
                .WithMany()
                .HasForeignKey(e => e.FromStateId)
                // Cascading from both the entity and the state would give Postgres two
                // delete paths to the same row; the entity cascade already covers cleanup.
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ToState)
                .WithMany()
                .HasForeignKey(e => e.ToStateId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureFormLayout(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FormLayout>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.EntityDefinitionId, e.ViewType }).IsUnique();
            entity.Property(e => e.Version).HasDefaultValue(1);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.ModifiedAt).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasOne(e => e.EntityDefinition)
                .WithMany()
                .HasForeignKey(e => e.EntityDefinitionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FormSection>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Label).IsRequired().HasMaxLength(256);
            entity.Property(e => e.ColumnCount).HasDefaultValue(1);
            entity.Property(e => e.Collapsed).HasDefaultValue(false);
            entity.HasOne(e => e.FormLayout)
                .WithMany(fl => fl.Sections)
                .HasForeignKey(e => e.FormLayoutId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FormSectionField>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ColumnSpan).HasDefaultValue(1);
            entity.Property(e => e.Widget).HasMaxLength(128);
            entity.HasOne(e => e.FormSection)
                .WithMany(fs => fs.Fields)
                .HasForeignKey(e => e.FormSectionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.FieldDefinition)
                .WithMany()
                .HasForeignKey(e => e.FieldDefinitionId);
        });
    }
}
