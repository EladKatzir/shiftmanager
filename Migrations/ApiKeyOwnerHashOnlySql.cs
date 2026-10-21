namespace ShiftManager.Migrations;

/// <summary>
/// Raw SQL applied by the ApiKeyOwnerHashOnly migration (P0-08, DEF-APIKEY): API keys become hash-only, revealed
/// once to their owner, and REST writes are credited to that owner. Pinned by ApiKeyOwnerMigrationTests, which run
/// the real migrations against a real SQLite file in WAL mode.
///
/// <para><b>Why the column is added with native SQL (ruling R21).</b> EF Core's SQLite generator adds a foreign
/// key by REBUILDING the table, and that rebuild wraps DROP/RENAME in <c>PRAGMA foreign_keys = 0/1</c>, which EF
/// emits as transaction-suppressed commands. A migration containing a suppressed command is not one transaction:
/// EF commits the steps before the PRAGMA and writes the history row in autocommit afterwards. A start killed in
/// between would leave the new columns and the irreversible data steps committed but the migration unrecorded, so
/// the next start would re-run it and fail on "duplicate column name". SQLite accepts a REFERENCES clause on
/// <c>ALTER TABLE ... ADD COLUMN</c> when the column's default is NULL, so adding the column together with its
/// foreign key natively needs no rebuild: every statement of the migration, including its history row, runs in one
/// transaction. The constraint name and action are the ones EF generates for the model
/// (<c>FK_ApiKeys_Users_ApprovedByUserId</c>, <c>ON DELETE SET NULL</c>); the model snapshot and Designer are
/// exactly as EF generated them.</para>
///
/// <para><b>Order is load-bearing.</b> The approver must be copied into ApprovedByUserId BEFORE CreatedBy is
/// overwritten with the requester; reversed, both columns would name the requester and the approver would be
/// lost.</para>
/// </summary>
public static class ApiKeyOwnerHashOnlySql
{
    /// <summary>
    /// Adds ApprovedByUserId with the foreign key EF's model defines for it (SetNull: deleting the approver must
    /// leave the owner's key working).
    /// </summary>
    public const string AddApprovedByUserIdColumn =
        "ALTER TABLE \"ApiKeys\" ADD \"ApprovedByUserId\" INTEGER NULL " +
        "CONSTRAINT \"FK_ApiKeys_Users_ApprovedByUserId\" REFERENCES \"Users\" (\"Id\") ON DELETE SET NULL;";

    /// <summary>
    /// The data steps, in order:
    /// <list type="number">
    /// <item>Today's CreatedBy is the approving reviewer — keep it as ApprovedByUserId.</item>
    /// <item>CreatedBy becomes the owner: the user whose approved request generated the key
    /// (ApiKeyRequests.GeneratedApiKeyId → RequestedBy). Regeneration keeps the key id, so the link holds for
    /// regenerated keys. A key without a request row keeps its CreatedBy and keeps working with today's REST
    /// identity (user decision RD-08; the QA-03 inventory lists such keys for a later reissue).</item>
    /// <item>Existing keys were shown to someone already, so they count as revealed and keep working by hash — no
    /// rotation (RD-05).</item>
    /// <item>The stored plaintext is erased. IRREVERSIBLE by design (approved): Down() cannot bring it back. The
    /// ApiKeyVacuum migration then removes the freed pages and stale WAL frames that still hold it.</item>
    /// </list>
    /// </summary>
    public static readonly IReadOnlyList<string> Backfill = new[]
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
    /// Down(): puts the approver back into CreatedBy, which is what the previous package's code expects there.
    /// Keys whose approver was deleted keep their owner. The erased plaintext cannot be restored.
    /// </summary>
    public const string RestoreApproverAsCreatedBy =
        "UPDATE \"ApiKeys\" SET \"CreatedBy\" = \"ApprovedByUserId\" WHERE \"ApprovedByUserId\" IS NOT NULL;";
}
