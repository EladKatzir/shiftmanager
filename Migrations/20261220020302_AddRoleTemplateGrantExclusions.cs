using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <inheritdoc />
    public partial class AddRoleTemplateGrantExclusions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RoleTemplateGrantExclusions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RoleTemplateId = table.Column<int>(type: "INTEGER", nullable: false),
                    GrantTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    TargetJobTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    RemovedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    RemovedByUserId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleTemplateGrantExclusions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RoleTemplateGrantExclusions_GrantTypes_GrantTypeId",
                        column: x => x.GrantTypeId,
                        principalTable: "GrantTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RoleTemplateGrantExclusions_RoleTemplates_RoleTemplateId",
                        column: x => x.RoleTemplateId,
                        principalTable: "RoleTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RoleTemplateGrantExclusions_GrantTypeId",
                table: "RoleTemplateGrantExclusions",
                column: "GrantTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_RoleTemplateGrantExclusions_RoleTemplateId_GrantTypeId_TargetJobTypeId",
                table: "RoleTemplateGrantExclusions",
                columns: new[] { "RoleTemplateId", "GrantTypeId", "TargetJobTypeId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RoleTemplateGrantExclusions");
        }
    }
}
