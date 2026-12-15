using FluentAssertions;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 fix round 1 (controller addition): every backup file name is unique even within one second (milliseconds plus a
/// random part), an existing file is never reused, and the exact anchored name patterns still recognise the new names
/// (and the old ones) and nothing that merely looks similar.
/// </summary>
public sealed class BackupUniqueNameTests : IDisposable
{
    private static readonly DateTime Instant = new(2026, 12, 15, 10, 10, 10, 123);

    private readonly BackupTestFolder _f = new();

    public void Dispose() => _f.Dispose();

    [Theory]
    [InlineData(BackupClass.Nightly)]
    [InlineData(BackupClass.Manual)]
    [InlineData(BackupClass.PreRestore)]
    [InlineData(BackupClass.PrePurge)]
    [InlineData(BackupClass.PreMigration)]
    public void NewPath_IsRecognisedAsItsKind_AndCarriesTheTimeToTheMillisecond(BackupClass kind)
    {
        var path = BackupFileNames.NewPath(_f.BackupsDir, kind, Instant, kind == BackupClass.Nightly ? "scheduled" : null);

        var name = Path.GetFileName(path);
        Path.GetDirectoryName(path).Should().Be(_f.BackupsDir);
        BackupFileNames.ClassOf(name).Should().Be(kind, name);
        BackupFileNames.TimestampOf(name).Should().Be(Instant, "the name carries the time down to the millisecond so same-second backups still sort");
        if (kind != BackupClass.PreMigration)
            BackupFileNames.ClassOf(name + ".zip").Should().Be(kind, "the zip of it is recognised too");
        if (kind == BackupClass.Nightly)
            name.Should().EndWith("-scheduled");
    }

    [Fact]
    public void NewPath_CalledManyTimesAtTheSameInstant_NeverReturnsAUsedName()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < 300; i++)
        {
            var path = BackupFileNames.NewPath(_f.BackupsDir, BackupClass.PrePurge, Instant);
            seen.Add(path).Should().BeTrue($"call {i} returned a name an earlier call already got");
            File.WriteAllText(path, "x");
        }
    }

    [Fact]
    public void NewPath_SkipsAName_WhoseRawFileOrZipExists()
    {
        var draws = new Queue<string>(new[] { "aaaaaa", "bbbbbb", "cccccc" });
        File.WriteAllText(_f.InBackups("backup_20261215_101010-123-aaaaaa.db"), "taken");
        File.WriteAllText(_f.InBackups("backup_20261215_101010-123-bbbbbb.db.zip"), "taken");

        var path = BackupFileNames.NewPath(_f.BackupsDir, BackupClass.Manual, Instant, null, draws.Dequeue);

        Path.GetFileName(path).Should().Be("backup_20261215_101010-123-cccccc.db");
        File.ReadAllText(_f.InBackups("backup_20261215_101010-123-aaaaaa.db")).Should().Be("taken");
    }

    [Fact]
    public void NewPath_WhenEveryCandidateIsTaken_ThrowsInsteadOfReusingOne()
    {
        var existing = _f.InBackups("pre_restore_20261215_101010-123-dddddd.db");
        File.WriteAllText(existing, "taken");

        var act = () => BackupFileNames.NewPath(_f.BackupsDir, BackupClass.PreRestore, Instant, null, () => "dddddd");

        act.Should().Throw<IOException>();
        File.ReadAllText(existing).Should().Be("taken");
    }

    [Theory]
    [InlineData("backup_20261215_101010-123-abcdef.db", BackupClass.Manual)]
    [InlineData("backup_20261215_101010-123-ABCDEF.db.zip", BackupClass.Manual)]
    [InlineData("pre_restore_20261215_101010-001-0a1b2c.db.zip", BackupClass.PreRestore)]
    [InlineData("pre_purge_20261215_101010-999-abcdef.db", BackupClass.PrePurge)]
    [InlineData("app.db.backup-20261215-030000-123-abcdef-scheduled", BackupClass.Nightly)]
    [InlineData("app.db.backup-20261215-030000-123-abcdef-startup.enc.zip", BackupClass.Nightly)]
    [InlineData("app.db.pre-migration-20261215-030000-123-abcdef", BackupClass.PreMigration)]
    [InlineData("backup_20261215_101010.db", BackupClass.Manual)]
    [InlineData("app.db.backup-20261215-030000-scheduled", BackupClass.Nightly)]
    [InlineData("app.db.pre-migration-20261215-030000", BackupClass.PreMigration)]
    public void ClassOf_RecognisesTheNewNamesAndTheOldOnes(string name, BackupClass expected) =>
        BackupFileNames.ClassOf(name).Should().Be(expected);

    [Theory]
    [InlineData("backup_20261215_101010-12-abcdef.db")]            // two-digit milliseconds
    [InlineData("backup_20261215_101010-123-abcde.db")]            // five hex digits
    [InlineData("backup_20261215_101010-123-abcdeg.db")]           // not hex
    [InlineData("backup_20261215_101010-123.db")]                  // no random part
    [InlineData("backup_20261215_101010-abcdef.db")]
    [InlineData("pre_purge_20261215_101010-123-abcdef.db.bak")]
    [InlineData("app.db.pre-migration-20261215-030000-123-abcdef.zip")]
    [InlineData("app.db.pre-migration-20261215-030000-123")]
    public void ClassOf_StillIgnoresNamesThatOnlyLookSimilar(string name) =>
        BackupFileNames.ClassOf(name).Should().BeNull();

    [Fact]
    public void TimestampOf_ReadsTheMillisecondsOfANewName_AndNoneFromAnOldName()
    {
        BackupFileNames.TimestampOf("backup_20261215_101010-007-abcdef.db.zip").Should().Be(new DateTime(2026, 12, 15, 10, 10, 10, 7));
        BackupFileNames.TimestampOf("backup_20261215_101010.db.zip").Should().Be(new DateTime(2026, 12, 15, 10, 10, 10));
        BackupFileNames.TimestampOf("app.db.backup-20261215-030000-scheduled").Should().Be(new DateTime(2026, 12, 15, 3, 0, 0));
    }

    [Fact]
    public void Policy_BackupsOfTheSameSecond_AreOrderedByTheirMilliseconds()
    {
        var files = Enumerable.Range(1, 7)
            .Select(i => new BackupFileEntry($"backup_20261215_101010-{i * 100:D3}-abcdef.db.zip", BackupClass.Manual,
                BackupFileNames.TimestampOf($"backup_20261215_101010-{i * 100:D3}-abcdef.db.zip")!.Value, 1000))
            .ToList();

        var deleted = BackupRetentionPolicy.SelectForDeletion(files, new BackupRetentionOptions(), new DateTime(2026, 12, 15, 11, 0, 0));

        deleted.Should().BeEquivalentTo(new[] { "backup_20261215_101010-100-abcdef.db.zip", "backup_20261215_101010-200-abcdef.db.zip" },
            "the two oldest of seven, although all seven were taken within one second");
    }
}
