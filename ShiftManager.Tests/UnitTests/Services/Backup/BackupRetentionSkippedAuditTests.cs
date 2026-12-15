using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Services;
using ShiftManager.Services.Backup;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Backup;

/// <summary>
/// PT-29 deferred item, now that PT-22's audit interface is in: when the nightly backup cannot be trusted to rotate on (it failed its
/// integrity check, could not be marked unverified, or could not be zipped) retention is skipped, and that is audited as
/// <c>BackupRetentionSkipped</c> through the system audit writer (a background job has no signed-in user and no desk of its own).
/// </summary>
public sealed class BackupRetentionSkippedAuditTests : IDisposable
{
    private readonly BackupTestFolder _f = new();
    private readonly List<AuditEntry> _written = new();

    public BackupRetentionSkippedAuditTests() => BackupTestFolder.CreateDatabase(_f.DbPath, rows: 250, tag: "live");

    public void Dispose() => _f.Dispose();

    private DatabaseBackupService NewService(Action<string, string>? move = null, ISystemAuditWriter? writer = null)
    {
        if (writer is null)
        {
            var mock = new Mock<ISystemAuditWriter>();
            mock.Setup(w => w.WriteAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
                .Callback<AuditEntry, CancellationToken>((e, _) => _written.Add(e))
                .ReturnsAsync(true);
            writer = mock.Object;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _f.ConnectionString,
            ["Backup:Directory"] = _f.BackupsDir,
        }).Build();
        var service = new DatabaseBackupService(configuration, NullLogger<DatabaseBackupService>.Instance, writer)
        {
            LegacyBackupDirectory = Path.Combine(_f.Root, "no-such-legacy-folder"),
            RenameRetryDelay = TimeSpan.Zero,
            MoveFile = move ?? ((from, to) => File.Move(from, to)),
        };
        return service;
    }

    [Fact]
    public async Task ANightlyThatFailsItsIntegrityCheck_AuditsThatRetentionWasSkipped()
    {
        BackupTestFolder.CorruptPages(_f.DbPath, 3, 10);

        var path = await NewService().PerformBackupAsync("scheduled");

        path.Should().NotBeNull();
        var row = _written.Should().ContainSingle(e => e.Action == "BackupRetentionSkipped").Subject;
        row.EntityType.Should().Be("Backup");
        row.Description.Should().Contain("integrity");
        row.Details.Should().Contain(Path.GetFileName(path!));
    }

    [Fact]
    public async Task AnUnverifiedBackupThatCouldNotBeRenamed_AuditsThatRetentionWasSkipped()
    {
        BackupTestFolder.CorruptPages(_f.DbPath, 3, 10);

        await NewService(move: (_, _) => throw new IOException("locked")).PerformBackupAsync("scheduled");

        var row = _written.Should().ContainSingle(e => e.Action == "BackupRetentionSkipped").Subject;
        row.Description.Should().Contain("integrity").And.Contain("rename");
    }

    [Fact]
    public async Task ABackupThatCouldNotBeZipped_AuditsThatRetentionWasSkipped()
    {
        using (BackupTestFolder.CorruptEveryZip())
        {
            var path = await NewService().PerformBackupAsync("scheduled");

            path.Should().NotBeNull("the raw backup is kept");
        }

        var row = _written.Should().ContainSingle(e => e.Action == "BackupRetentionSkipped").Subject;
        row.Description.Should().Contain("zip");
    }

    [Fact]
    public async Task AHealthyNightly_WritesNoRetentionSkippedRow()
    {
        var path = await NewService().PerformBackupAsync("scheduled");

        path.Should().NotBeNull();
        _written.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAuditWriterThatThrows_NeverCostsTheBackup()
    {
        BackupTestFolder.CorruptPages(_f.DbPath, 3, 10);
        var writer = new Mock<ISystemAuditWriter>();
        writer.Setup(w => w.WriteAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("audit store down"));

        var path = await NewService(writer: writer.Object).PerformBackupAsync("scheduled");

        path.Should().NotBeNull();
        File.Exists(path).Should().BeTrue();
    }

    [Fact]
    public async Task WithoutAWriter_TheServiceStillWorks()
    {
        BackupTestFolder.CorruptPages(_f.DbPath, 3, 10);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _f.ConnectionString,
            ["Backup:Directory"] = _f.BackupsDir,
        }).Build();
        var service = new DatabaseBackupService(configuration, NullLogger<DatabaseBackupService>.Instance)
        {
            LegacyBackupDirectory = Path.Combine(_f.Root, "no-such-legacy-folder"),
        };

        (await service.PerformBackupAsync("scheduled")).Should().NotBeNull();
    }
}
