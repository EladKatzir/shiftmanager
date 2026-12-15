using FluentAssertions;
using Microsoft.Extensions.Configuration;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 re-review M-9: the copy of the database taken on start before a migration (Q27 = B: never zipped) and its rotation
/// (the newest <c>Backup:Retention:PreMigration</c> are kept). The code lives in <see cref="PreMigrationBackup"/> so that it can be
/// tested without booting the application; <c>Program.cs</c> calls it (a source pin below) and the server boot smoke tests start it.
/// </summary>
public sealed class PreMigrationBackupTests : IDisposable
{
    private readonly BackupTestFolder _f = new();

    public PreMigrationBackupTests()
    {
        BackupTestFolder.CreateDatabase(_f.DbPath, rows: 100, tag: "live");
        Directory.CreateDirectory(_f.BackupsDir);
    }

    public void Dispose() => _f.Dispose();

    private static IConfiguration Config(Dictionary<string, string?>? extra = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(extra ?? new Dictionary<string, string?>()).Build();

    private IEnumerable<string> Names(string pattern = "*") =>
        Directory.GetFiles(_f.BackupsDir, pattern).Select(Path.GetFileName).OfType<string>().OrderBy(n => n, StringComparer.Ordinal);

    [Fact]
    public void TakeAndRotate_CopiesTheDatabaseUnderAPreMigrationName_AndNeverZipsIt()
    {
        var now = DateTime.Now;

        var result = PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), now);

        result.CopyPath.Should().NotBeNull();
        var name = Path.GetFileName(result.CopyPath!);
        BackupFileNames.ClassOf(name).Should().Be(BackupClass.PreMigration);
        name.Should().NotEndWith(".zip");
        BackupTestFolder.Sha256Hex(result.CopyPath!).Should().Be(BackupTestFolder.Sha256Hex(_f.DbPath), "a byte-for-byte copy for a fast rollback");
        result.CopyKilobytes.Should().BeApproximately(new FileInfo(_f.DbPath).Length / 1024.0, 0.01);
        result.Deleted.Should().BeEmpty();
        result.RotationError.Should().BeNull();
    }

    [Fact]
    public void TakeAndRotate_NoDatabaseFileYet_TakesNoCopy()
    {
        var result = PreMigrationBackup.TakeAndRotate(Path.Combine(_f.Root, "missing.db"), _f.BackupsDir, Config(), DateTime.Now);

        result.CopyPath.Should().BeNull();
        Names().Should().BeEmpty();
    }

    [Fact]
    public void TakeAndRotate_KeepsTheNewestThreeCopies_ByDefault_AndTheNewOneIsAmongThem()
    {
        var now = DateTime.Now;
        var older = Enumerable.Range(1, 5).Select(i => $"app.db.pre-migration-{now.Date.AddDays(-i):yyyyMMdd}-030000").ToList();
        foreach (var n in older) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddDays(-1));

        var result = PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), now);

        Names("app.db.pre-migration-*").Should().HaveCount(3);
        File.Exists(result.CopyPath!).Should().BeTrue();
        File.Exists(_f.InBackups(older[0])).Should().BeTrue("the newest old copy stays");
        File.Exists(_f.InBackups(older[1])).Should().BeTrue();
        File.Exists(_f.InBackups(older[2])).Should().BeFalse();
        result.Deleted.Should().BeEquivalentTo(older.Skip(2));
    }

    [Fact]
    public void TakeAndRotate_HonoursTheConfiguredCount()
    {
        var now = DateTime.Now;
        foreach (var i in Enumerable.Range(1, 5))
            BackupTestFolder.TouchFile(_f.BackupsDir, $"app.db.pre-migration-{now.Date.AddDays(-i):yyyyMMdd}-030000", now.AddDays(-1));

        PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(new() { ["Backup:Retention:PreMigration"] = "1" }), now);

        Names("app.db.pre-migration-*").Should().HaveCount(1, "only the copy just taken");
    }

    [Fact]
    public void TakeAndRotate_LeavesEverythingThatIsNotAPreMigrationCopyAlone()
    {
        var now = DateTime.Now;
        foreach (var i in Enumerable.Range(1, 5))
            BackupTestFolder.TouchFile(_f.BackupsDir, $"app.db.pre-migration-{now.Date.AddDays(-i):yyyyMMdd}-030000", now.AddDays(-1));
        var keep = new[]
        {
            "app.db.pre-migration-notes",                                       // hand-placed, not one of our names
            "app.db.backup-20250101-030000-scheduled.zip",                      // a nightly
            "backup_20250101_101010.db.zip",                                    // a manual
            "pre_purge_20250101_101010.db.zip",                                 // a safety copy
        };
        foreach (var n in keep) BackupTestFolder.TouchFile(_f.BackupsDir, n, now.AddYears(-1));
        var future = $"app.db.pre-migration-{now.AddDays(30):yyyyMMdd}-030000";
        BackupTestFolder.TouchFile(_f.BackupsDir, future, now);

        PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), now);

        keep.Concat(new[] { future }).Should().OnlyContain(n => File.Exists(_f.InBackups(n)));
    }

    [Fact]
    public void TakeAndRotate_TwoCopiesInTheSameSecond_NeverOverwriteEachOther()
    {
        var now = DateTime.Now;

        var a = PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), now);
        var b = PreMigrationBackup.TakeAndRotate(_f.DbPath, _f.BackupsDir, Config(), now);

        a.CopyPath.Should().NotBe(b.CopyPath);
        File.Exists(a.CopyPath!).Should().BeTrue();
        File.Exists(b.CopyPath!).Should().BeTrue();
    }

    [Fact]
    public void ProgramCs_TakesAndRotatesThePreMigrationCopyThroughThisHelper()
    {
        // Program.cs is top-level code and cannot be called from a test; this pins that it uses the tested helper (and so cannot
        // drift back to a private copy of the rotation).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Program.cs")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root holds Program.cs");

        var source = File.ReadAllText(Path.Combine(dir!.FullName, "Program.cs"));

        source.Should().Contain("PreMigrationBackup.TakeAndRotate(");
        source.Should().NotContain("BackupClass.PreMigration", "the pre-migration naming and rotation live in PreMigrationBackup");
    }
}
