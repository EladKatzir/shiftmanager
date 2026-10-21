using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShiftManager.Data;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// A database FILE in the state of a production database just before the P0-08 release: created by the app's REAL
/// migrations up to the one preceding <c>ApiKeyOwnerHashOnly</c>, then switched to WAL mode (Program.cs does that
/// after every start, so every site database is in WAL mode). Built once per test run — applying ~265 migrations
/// takes seconds — and copied by each test, so no test ever touches a shared or real database.
/// </summary>
public sealed class PreP008DatabaseTemplate : IDisposable
{
    public const string CollectionName = "PreP008DatabaseTemplate";

    private readonly string _directory;

    public PreP008DatabaseTemplate()
    {
        _directory = NewTempDirectory();
        TemplatePath = Path.Combine(_directory, "template.db");
        var connectionString = ConnectionStringFor(TemplatePath);

        using (var ctx = Context(connectionString))
        {
            var all = ctx.Database.GetMigrations().ToList();
            var index = all.FindIndex(m => m.EndsWith("_ApiKeyOwnerHashOnly", StringComparison.Ordinal));
            if (index < 1)
                throw new InvalidOperationException("Migration ApiKeyOwnerHashOnly not found (or it is the first migration).");
            OwnerHashOnlyMigrationId = all[index];
            PreviousMigrationId = all[index - 1];
            VacuumMigrationId = all.Single(m => m.EndsWith("_ApiKeyVacuum", StringComparison.Ordinal));

            ctx.GetService<IMigrator>().Migrate(PreviousMigrationId);
            ctx.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        }

        // Closing the last connection checkpoints the WAL and deletes it, so the template is one self-contained file.
        SqliteConnection.ClearPool(new SqliteConnection(connectionString));
    }

    public string TemplatePath { get; }
    public string PreviousMigrationId { get; }
    public string OwnerHashOnlyMigrationId { get; }
    public string VacuumMigrationId { get; }

    /// <summary>Copies the template into <paramref name="directory"/> and returns the copy's path.</summary>
    public string CopyTo(string directory, string fileName = "app.db")
    {
        var path = Path.Combine(directory, fileName);
        File.Copy(TemplatePath, path);
        return path;
    }

    public static string NewTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ShiftManager.Tests", "p008-mig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string ConnectionStringFor(string path) =>
        new SqliteConnectionStringBuilder { DataSource = path }.ToString();

    public static AppDbContext Context(string connectionString, params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString);
        // Command interceptors are not part of EF's internal-service-provider key (only ISingletonInterceptor is),
        // so adding them creates no extra provider.
        if (interceptors.Length > 0)
            builder.AddInterceptors(interceptors);
        return new AppDbContext(builder.Options);
    }

    /// <summary>Releases pooled connections to <paramref name="path"/> so its files can be inspected or deleted.</summary>
    public static void ReleaseConnections(string path) =>
        SqliteConnection.ClearPool(new SqliteConnection(ConnectionStringFor(path)));

    public void Dispose()
    {
        ReleaseConnections(TemplatePath);
        DeleteDirectory(_directory);
    }

    /// <summary>
    /// Deletes a test's temp folder. Deliberately not best-effort: a failure means a connection to one of its databases
    /// was left open, which is a leak in the test, not noise to hide.
    /// </summary>
    public static void DeleteDirectory(string directory) => Directory.Delete(directory, recursive: true);
}

[CollectionDefinition(PreP008DatabaseTemplate.CollectionName)]
public sealed class PreP008DatabaseTemplateShared : ICollectionFixture<PreP008DatabaseTemplate>
{
}
