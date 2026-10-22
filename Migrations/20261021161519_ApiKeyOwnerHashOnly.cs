using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <summary>
    /// P0-08 (DEF-APIKEY): API keys become hash-only. Adds the approver column and the reveal timestamp, makes
    /// CreatedBy the key's owner (the requester), marks existing keys revealed and erases the stored plaintext.
    /// Pinned by ApiKeyOwnerMigrationTests, which run the real migrations against a real SQLite file in WAL mode.
    ///
    /// <para><b>FROZEN.</b> This migration is applied to site databases. Its SQL lives here, private to it, so that no
    /// shared code can change what an applied migration does; never edit these statements — write a new migration.</para>
    ///
    /// <para><b>Why the approver column is added with native SQL (ruling R21).</b> EF Core's SQLite generator adds a
    /// foreign key by REBUILDING the table, and that rebuild wraps DROP/RENAME in <c>PRAGMA foreign_keys = 0/1</c>, which
    /// EF emits as transaction-suppressed commands. A migration containing a suppressed command is not one transaction:
    /// EF commits the steps before the PRAGMA and writes the history row in autocommit afterwards, so a start killed in
    /// between would leave the new columns and the irreversible data steps committed but the migration unrecorded, and
    /// the next start would fail on "duplicate column name". SQLite accepts a REFERENCES clause on
    /// <c>ALTER TABLE ... ADD COLUMN</c> when the column's default is NULL, so adding the column together with its
    /// foreign key natively needs no rebuild: this whole migration, including its history row, is ONE transaction. The
    /// constraint name and action are the ones EF generates for the model (<c>FK_ApiKeys_Users_ApprovedByUserId</c>,
    /// <c>ON DELETE SET NULL</c>); the model snapshot and Designer are exactly as EF generated them.</para>
    ///
    /// <para>The VACUUM that removes the plaintext from freed pages is the separate, final migration ApiKeyVacuum, so an
    /// interrupted VACUUM never re-runs these irreversible steps.</para>
    /// </summary>
    public partial class ApiKeyOwnerHashOnly : Migration
    {
        /// <summary>
        /// Adds ApprovedByUserId with the foreign key EF's model defines for it (SetNull: deleting the approver must leave
        /// the owner's key working).
        /// </summary>
        private const string AddApprovedByUserIdColumn =
            "ALTER TABLE \"ApiKeys\" ADD \"ApprovedByUserId\" INTEGER NULL " +
            "CONSTRAINT \"FK_ApiKeys_Users_ApprovedByUserId\" REFERENCES \"Users\" (\"Id\") ON DELETE SET NULL;";

        /// <summary>
        /// The data steps, in order — the order is load-bearing:
        /// <list type="number">
        /// <item>Today's CreatedBy is the approving reviewer — keep it as ApprovedByUserId. This must run BEFORE
        /// CreatedBy is overwritten, or both columns would name the requester and the approver would be lost.</item>
        /// <item>CreatedBy becomes the owner: the user whose approved request generated the key
        /// (ApiKeyRequests.GeneratedApiKeyId → RequestedBy). Regeneration keeps the key id, so the link holds for
        /// regenerated keys. A key without a request row keeps its CreatedBy and keeps working with today's REST
        /// identity (user decision RD-08; the QA-03 inventory lists such keys for a later reissue).</item>
        /// <item>Existing keys were shown to someone already, so they count as revealed and keep working by hash — no
        /// rotation (RD-05).</item>
        /// <item>The stored plaintext is erased. IRREVERSIBLE by design (approved): Down() cannot bring it back.</item>
        /// </list>
        /// </summary>
        private static readonly string[] Backfill =
        {
            "UPDATE \"ApiKeys\" SET \"ApprovedByUserId\" = \"CreatedBy\";",

            "UPDATE \"ApiKeys\" SET \"CreatedBy\" = (" +
            "SELECT r.\"RequestedBy\" FROM \"ApiKeyRequests\" AS r " +
            "WHERE r.\"GeneratedApiKeyId\" = \"ApiKeys\".\"Id\" ORDER BY r.\"Id\" LIMIT 1) " +
            "WHERE EXISTS (SELECT 1 FROM \"ApiKeyRequests\" AS r WHERE r.\"GeneratedApiKeyId\" = \"ApiKeys\".\"Id\");",

            "UPDATE \"ApiKeys\" SET \"RevealedAt\" = \"CreatedAt\";",

            "UPDATE \"ApiKeys\" SET \"PlainTextKey\" = NULL;",
        };

        /// <summary>
        /// Down(): puts the approver back into CreatedBy, which is what the previous package's code expects there. Keys
        /// whose approver was deleted keep their owner. The erased plaintext cannot be restored.
        /// </summary>
        private const string RestoreApproverAsCreatedBy =
            "UPDATE \"ApiKeys\" SET \"CreatedBy\" = \"ApprovedByUserId\" WHERE \"ApprovedByUserId\" IS NOT NULL;";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(AddApprovedByUserIdColumn);

            migrationBuilder.AddColumn<DateTime>(
                name: "RevealedAt",
                table: "ApiKeys",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_ApprovedByUserId",
                table: "ApiKeys",
                column: "ApprovedByUserId");

            foreach (var sql in Backfill)
            {
                migrationBuilder.Sql(sql);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The erased plaintext cannot come back (by design). Restore what the previous package keeps in
            // CreatedBy (the approver) before the column that holds it is dropped.
            migrationBuilder.Sql(RestoreApproverAsCreatedBy);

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
