using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <inheritdoc />
    public partial class AddShiftTabCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShiftTabCategories",
                columns: table => new
                {
                    ShiftTabId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShiftCategoryId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShiftTabCategories", x => new { x.ShiftTabId, x.ShiftCategoryId });
                    table.ForeignKey(
                        name: "FK_ShiftTabCategories_ShiftCategories_ShiftCategoryId",
                        column: x => x.ShiftCategoryId,
                        principalTable: "ShiftCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ShiftTabCategories_ShiftTabs_ShiftTabId",
                        column: x => x.ShiftTabId,
                        principalTable: "ShiftTabs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShiftTabCategories_ShiftCategoryId",
                table: "ShiftTabCategories",
                column: "ShiftCategoryId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShiftTabCategories");
        }
    }
}
