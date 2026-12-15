using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <inheritdoc />
    public partial class AddSidebarHideRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SidebarHideRules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RoleTemplateId = table.Column<int>(type: "INTEGER", nullable: true),
                    JobTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    MoleculeId = table.Column<int>(type: "INTEGER", nullable: true),
                    DeskCompanyId = table.Column<int>(type: "INTEGER", nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    CreatedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SidebarHideRules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SidebarHideRuleItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RuleId = table.Column<int>(type: "INTEGER", nullable: false),
                    NavKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SidebarHideRuleItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SidebarHideRuleItems_SidebarHideRules_RuleId",
                        column: x => x.RuleId,
                        principalTable: "SidebarHideRules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SidebarHideRuleItems_RuleId_NavKey",
                table: "SidebarHideRuleItems",
                columns: new[] { "RuleId", "NavKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SidebarHideRuleItems");

            migrationBuilder.DropTable(
                name: "SidebarHideRules");
        }
    }
}
