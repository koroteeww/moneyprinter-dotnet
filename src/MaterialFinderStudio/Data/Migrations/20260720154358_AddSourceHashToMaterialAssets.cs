using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MaterialFinderStudio.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSourceHashToMaterialAssets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RawJson",
                table: "material_assets",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RawJson",
                table: "material_assets");
        }
    }
}
