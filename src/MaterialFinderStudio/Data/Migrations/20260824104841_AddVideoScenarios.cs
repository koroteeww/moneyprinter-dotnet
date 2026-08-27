using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MaterialFinderStudio.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddVideoScenarios : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "video_scenarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TaskItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    JsonPayload = table.Column<string>(type: "text", nullable: false),
                    ValidationErrors = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ModelName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_video_scenarios", x => x.Id);
                    table.ForeignKey(
                        name: "FK_video_scenarios_task_items_TaskItemId",
                        column: x => x.TaskItemId,
                        principalTable: "task_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_video_scenarios_TaskItemId_CreatedAtUtc",
                table: "video_scenarios",
                columns: new[] { "TaskItemId", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "video_scenarios");
        }
    }
}
