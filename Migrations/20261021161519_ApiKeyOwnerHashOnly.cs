using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <summary>
    /// P0-08 (DEF-APIKEY): API keys become hash-only. Adds the approver column and the reveal timestamp, makes
    /// CreatedBy the key's owner (the requester), marks existing keys revealed and erases the stored plaintext.
    /// See <see cref="ApiKeyOwnerHashOnlySql"/> for why the approver column is added with native SQL instead of
    /// EF's AddColumn + AddForeignKey: without a table rebuild there is no transaction-suppressed command, so this
    /// whole migration — including its history row — is ONE transaction, and a start killed part-way leaves
    /// nothing behind. The VACUUM that removes the plaintext from freed pages is the separate, final migration
    /// ApiKeyVacuum, so an interrupted VACUUM never re-runs these irreversible steps.
    /// </summary>
    public partial class ApiKeyOwnerHashOnly : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(ApiKeyOwnerHashOnlySql.AddApprovedByUserIdColumn);

            migrationBuilder.AddColumn<DateTime>(
                name: "RevealedAt",
                table: "ApiKeys",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_ApprovedByUserId",
                table: "ApiKeys",
                column: "ApprovedByUserId");

            foreach (var sql in ApiKeyOwnerHashOnlySql.Backfill)
            {
                migrationBuilder.Sql(sql);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The erased plaintext cannot come back (by design). Restore what the previous package keeps in
            // CreatedBy (the approver) before the column that holds it is dropped.
            migrationBuilder.Sql(ApiKeyOwnerHashOnlySql.RestoreApproverAsCreatedBy);

            migrationBuilder.DropForeignKey(
                name: "FK_ApiKeys_Users_ApprovedByUserId",
                table: "ApiKeys");

            migrationBuilder.DropIndex(
                name: "IX_ApiKeys_ApprovedByUserId",
                table: "ApiKeys");

            migrationBuilder.DropColumn(
                name: "ApprovedByUserId",
                table: "ApiKeys");

            migrationBuilder.DropColumn(
                name: "RevealedAt",
                table: "ApiKeys");
        }
    }
}
