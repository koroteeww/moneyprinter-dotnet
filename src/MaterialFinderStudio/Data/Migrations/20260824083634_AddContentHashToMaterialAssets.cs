using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MaterialFinderStudio.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddContentHashToMaterialAssets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_material_assets_TaskItemId",
                table: "material_assets");

            migrationBuilder.AddColumn<string>(
                name: "ContentHashSha256",
                table: "material_assets",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_material_assets_TaskItemId_ContentHashSha256",
                table: "material_assets",
                columns: new[] { "TaskItemId", "ContentHashSha256" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_material_assets_TaskItemId_ContentHashSha256",
                table: "material_assets");

            migrationBuilder.DropColumn(
                name: "ContentHashSha256",
                table: "material_assets");

            migrationBuilder.CreateIndex(
                name: "IX_material_assets_TaskItemId",
                table: "material_assets",
                column: "TaskItemId");
        }
    }
}
