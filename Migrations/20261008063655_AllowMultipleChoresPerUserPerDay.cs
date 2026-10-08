using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <inheritdoc />
    public partial class AllowMultipleChoresPerUserPerDay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Chores_CompanyId_UserId_Date_CanceledAt",
                table: "Chores");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Chores_CompanyId_UserId_Date_CanceledAt",
                table: "Chores",
                columns: new[] { "CompanyId", "UserId", "Date", "CanceledAt" },
                unique: true,
                filter: "CanceledAt IS NULL");
        }
    }
}
