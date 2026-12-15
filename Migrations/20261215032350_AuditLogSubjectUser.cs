using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <summary>
    /// PT-22: the structured subject of an audit row. Additive only: one nullable integer column on AuditLogs (no foreign key,
    /// old rows keep NULL and are never rewritten) and two indexes for the per-person and per-entity history lookups.
    /// </summary>
    public partial class AuditLogSubjectUser : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SubjectUserId",
                table: "AuditLogs",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_CompanyId_EntityType_EntityId",
                table: "AuditLogs",
                columns: new[] { "CompanyId", "EntityType", "EntityId" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_CompanyId_SubjectUserId_Timestamp",
                table: "AuditLogs",
                columns: new[] { "CompanyId", "SubjectUserId", "Timestamp" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AuditLogs_CompanyId_EntityType_EntityId",
                table: "AuditLogs");

            migrationBuilder.DropIndex(
                name: "IX_AuditLogs_CompanyId_SubjectUserId_Timestamp",
                table: "AuditLogs");

            migrationBuilder.DropColumn(
                name: "SubjectUserId",
                table: "AuditLogs");
        }
    }
}
