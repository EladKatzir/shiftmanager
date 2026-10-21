using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftManager.Migrations
{
    /// <summary>
    /// P0-08 (DEF-APIKEY, RD-05): rewrites the database so the API-key plaintext that ApiKeyOwnerHashOnly nulled
    /// survives in no freed page, then truncates the WAL (the app runs in WAL mode) so no stale frame holds it
    /// either.
    ///
    /// <para><b>Why a separate, final migration.</b> Both statements must run outside a transaction, and EF commits
    /// the preceding migrations' steps before a suppressed command and records this migration only after it. If
    /// the first start dies during VACUUM (IIS startupTimeLimit, a full disk — VACUUM needs about one database-size
    /// of temporary space), only this idempotent migration re-runs on the next start, never the irreversible data
    /// steps. The crash also leaves EF Core 9's SQLite migration lock row behind; StartupMigrator removes it under
    /// an OS-level lock, which is what lets that next start proceed at all (ruling R20).</para>
    ///
    /// <para>Plaintext in backups taken before this migration (including the startup pre-migration copy) is an
    /// accepted residual (RD-05; release note: delete old backups per site policy).</para>
    /// </summary>
    public partial class ApiKeyVacuum : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("VACUUM;", suppressTransaction: true);
            migrationBuilder.Sql("PRAGMA wal_checkpoint(TRUNCATE);", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: VACUUM and a checkpoint change no schema or data.
        }
    }
}
