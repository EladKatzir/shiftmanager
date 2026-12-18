using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <inheritdoc />
    public partial class AddHomeRotationProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "HomeGeneratedThrough",
                table: "Users",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "GeneratedByHomeTypeId",
                table: "ShiftAssignments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ShiftAssignments_GeneratedByHomeTypeId_UserId",
                table: "ShiftAssignments",
                columns: new[] { "GeneratedByHomeTypeId", "UserId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShiftAssignments_GeneratedByHomeTypeId_UserId",
                table: "ShiftAssignments");

            migrationBuilder.DropColumn(
                name: "HomeGeneratedThrough",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "GeneratedByHomeTypeId",
                table: "ShiftAssignments");
        }
    }
}
