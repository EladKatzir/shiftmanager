using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <inheritdoc />
    public partial class AddShiftTabOwnCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TabGroupId",
                table: "ShiftTabShiftTypes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ShiftTabGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ShiftTabId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    Color = table.Column<string>(type: "TEXT", maxLength: 7, nullable: true),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftTabGroups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ShiftTabGroups_ShiftTabs_ShiftTabId",
                        column: x => x.ShiftTabId,
                        principalTable: "ShiftTabs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftTabShiftTypes_TabGroupId",
                table: "ShiftTabShiftTypes",
                column: "TabGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftTabGroups_ShiftTabId",
                table: "ShiftTabGroups",
                column: "ShiftTabId");

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftTabShiftTypes_ShiftTabGroups_TabGroupId",
                table: "ShiftTabShiftTypes",
                column: "TabGroupId",
                principalTable: "ShiftTabGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ShiftTabShiftTypes_ShiftTabGroups_TabGroupId",
                table: "ShiftTabShiftTypes");

            migrationBuilder.DropTable(
                name: "ShiftTabGroups");

            migrationBuilder.DropIndex(
                name: "IX_ShiftTabShiftTypes_TabGroupId",
                table: "ShiftTabShiftTypes");

            migrationBuilder.DropColumn(
                name: "TabGroupId",
                table: "ShiftTabShiftTypes");
        }
    }
}
