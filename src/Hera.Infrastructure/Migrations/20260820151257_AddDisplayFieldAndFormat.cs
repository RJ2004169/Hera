using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hera.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDisplayFieldAndFormat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Format",
                table: "FieldDefinitions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "DisplayField",
                table: "EntityDefinitions",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Format",
                table: "FieldDefinitions");

            migrationBuilder.DropColumn(
                name: "DisplayField",
                table: "EntityDefinitions");
        }
    }
}
