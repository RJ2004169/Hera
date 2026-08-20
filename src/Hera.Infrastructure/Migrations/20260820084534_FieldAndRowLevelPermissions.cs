using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hera.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FieldAndRowLevelPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PermissionRules_RoleId_EntityDefinitionId_PermissionType",
                table: "PermissionRules");

            migrationBuilder.DropColumn(
                name: "GrantLevel",
                table: "PermissionRules");

            migrationBuilder.AddColumn<string>(
                name: "ConditionExpression",
                table: "PermissionRules",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FieldDefinitionId",
                table: "PermissionRules",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SecurityVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    ModifiedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecurityVersions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PermissionRules_FieldDefinitionId",
                table: "PermissionRules",
                column: "FieldDefinitionId");

            migrationBuilder.CreateIndex(
                name: "IX_PermissionRules_RoleId_EntityDefinitionId_FieldDefinitionId~",
                table: "PermissionRules",
                columns: new[] { "RoleId", "EntityDefinitionId", "FieldDefinitionId", "PermissionType" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_PermissionRules_FieldDefinitions_FieldDefinitionId",
                table: "PermissionRules",
                column: "FieldDefinitionId",
                principalTable: "FieldDefinitions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PermissionRules_FieldDefinitions_FieldDefinitionId",
                table: "PermissionRules");

            migrationBuilder.DropTable(
                name: "SecurityVersions");

            migrationBuilder.DropIndex(
                name: "IX_PermissionRules_FieldDefinitionId",
                table: "PermissionRules");

            migrationBuilder.DropIndex(
                name: "IX_PermissionRules_RoleId_EntityDefinitionId_FieldDefinitionId~",
                table: "PermissionRules");

            migrationBuilder.DropColumn(
                name: "ConditionExpression",
                table: "PermissionRules");

            migrationBuilder.DropColumn(
                name: "FieldDefinitionId",
                table: "PermissionRules");

            migrationBuilder.AddColumn<int>(
                name: "GrantLevel",
                table: "PermissionRules",
                type: "integer",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.CreateIndex(
                name: "IX_PermissionRules_RoleId_EntityDefinitionId_PermissionType",
                table: "PermissionRules",
                columns: new[] { "RoleId", "EntityDefinitionId", "PermissionType" },
                unique: true);
        }
    }
}
