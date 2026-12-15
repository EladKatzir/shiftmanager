using System.Diagnostics;
using FluentAssertions;
using ShiftManager.Services.Housekeeping;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>
/// Batch-2 review I-1: the archive zips hold personal data the application's own erasure paths do not reach, and an edited zip fails its
/// manifest checksum (the next run would set it aside, still holding the data). <c>scripts/Remove-HousekeepingArchiveRows.ps1</c> is the
/// documented way to take one person's rows out: it rewrites the zip with its manifest (row count, id range, SHA-256) rebuilt. These tests
/// run the real script on a real archive and then let the real archiver read the result.
/// </summary>
public sealed class ArchiveErasureScriptTests : IAsyncLifetime
{
    private const string Person = "erase.me@example.test";
    private static readonly HousekeepingTable Table = HousekeepingTable.AuditLogs;

    private HousekeepingWorld _w = null!;
    private MonthlyArchiver _a = null!;

    public async Task InitializeAsync()
    {
        _w = await HousekeepingWorld.CreateAsync();
        _a = _w.NewArchiver();
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private static DateTime D(int day) => new(2026, 9, day, 8, 0, 0, DateTimeKind.Utc);

    private string Zip => _w.ZipPath(Table, "2026-09");

    private static string ScriptPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Program.cs")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root holds Program.cs");
        return Path.Combine(dir!.FullName, "scripts", "Remove-HousekeepingArchiveRows.ps1");
    }

    private static (int ExitCode, string Output) RunScript(string archiveRoot, bool apply, params string[] match)
    {
        File.Exists(ScriptPath()).Should().BeTrue("the erasure script is part of the release");
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", ScriptPath(), "-ArchiveRoot", archiveRoot })
            start.ArgumentList.Add(arg);
        start.ArgumentList.Add("-Match");
        start.ArgumentList.Add(string.Join(",", match));
        if (apply)
            start.ArgumentList.Add("-Apply");

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit(120_000).Should().BeTrue("the script finishes");
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    /// <summary>Six September audit rows, two of them mentioning <see cref="Person"/>, archived in DryRun (the zip is a copy) and then removed from the database as the application's own erasure would.</summary>
    private async Task SeedZipAndEraseFromTheDatabaseAsync()
    {
        await _w.AddAuditAsync("Seed", D(1), D(3), D(4), D(6));
        await _w.AddAuditAsync("Mail " + Person, D(2), D(5));
        (await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun)).Verified.Should().BeTrue();
        HousekeepingWorld.RowsOf(Zip).Should().HaveCount(6);
        _w.Execute($"DELETE FROM AuditLogs WHERE Action LIKE '%{Person}%'");
    }

    [Fact]
    public async Task WithoutApply_ItOnlyReports_AndChangesNothing()
    {
        await SeedZipAndEraseFromTheDatabaseAsync();
        var before = File.ReadAllBytes(Zip);

        var (exit, output) = RunScript(_w.ArchiveRoot, apply: false, Person);

        exit.Should().Be(0, output);
        output.Should().Contain("2", "it reports how many rows match").And.Contain("2026-09.zip");
        File.ReadAllBytes(Zip).Should().Equal(before);
    }

    [Fact]
    public async Task WithApply_TheRowsAreGone_TheManifestIsRebuilt_AndTheArchiverStillAcceptsTheZip()
    {
        await SeedZipAndEraseFromTheDatabaseAsync();

        var (exit, output) = RunScript(_w.ArchiveRoot, apply: true, Person);

        exit.Should().Be(0, output);
        var rows = HousekeepingWorld.RowsOf(Zip);
        rows.Should().HaveCount(4);
        System.Text.Encoding.UTF8.GetString(HousekeepingWorld.ReadEntry(Zip, "rows.jsonl")).Should().NotContain(Person);
        using var manifest = HousekeepingWorld.ManifestOf(Zip);
        manifest.RootElement.GetProperty("rowCount").GetInt32().Should().Be(4);
        manifest.RootElement.GetProperty("minId").GetInt64().Should().Be(rows.Min(r => r.RootElement.GetProperty("Id").GetInt64()));
        manifest.RootElement.GetProperty("maxId").GetInt64().Should().Be(rows.Max(r => r.RootElement.GetProperty("Id").GetInt64()));
        manifest.RootElement.GetProperty("sha256").GetString().Should().Be(HousekeepingWorld.Sha256Hex(HousekeepingWorld.ReadEntry(Zip, "rows.jsonl")));
        _w.FilesOf(Table, "*.tmp").Should().BeEmpty("no scratch file is left behind");

        // The real archiver reads the rewritten zip: it verifies, covers the four rows still in the database, and nothing is set aside.
        var result = await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.Apply);
        result.Error.Should().BeNull();
        result.Verified.Should().BeTrue();
        result.Deleted.Should().Be(4);
        _w.FilesOf(Table, "2026-09*").Should().Equal("2026-09.zip");
    }

    [Fact]
    public async Task AZipWhoseEveryRowMatches_IsRemoved_AndOneWithoutAMatchIsLeftAlone()
    {
        await _w.AddAuditAsync("Mail " + Person, D(2), D(5));
        await _a.ArchiveMonthAsync(Table, 2026, 9, HousekeepingMode.DryRun);
        var untouched = _w.ZipPath(HousekeepingTable.ApiRequestLogs, "2026-09");
        await _w.AddApiRequestLogsAsync(D(2), D(3));
        await _a.ArchiveMonthAsync(HousekeepingTable.ApiRequestLogs, 2026, 9, HousekeepingMode.DryRun);
        var before = File.ReadAllBytes(untouched);

        var (exit, output) = RunScript(_w.ArchiveRoot, apply: true, Person);

        exit.Should().Be(0, output);
        File.Exists(Zip).Should().BeFalse("a zip with no row left is deleted");
        File.ReadAllBytes(untouched).Should().Equal(before, "a zip with no matching row is not rewritten");
    }

    [Fact]
    public async Task AFileThatIsNotAnArchiveZip_IsReportedAndSkipped_NotDamaged()
    {
        await SeedZipAndEraseFromTheDatabaseAsync();
        var stray = Path.Combine(_w.ArchiveRoot, Table.ToString(), "notes.zip");
        File.WriteAllText(stray, "not a zip");

        var (exit, output) = RunScript(_w.ArchiveRoot, apply: true, Person);

        exit.Should().Be(0, output);
        File.ReadAllText(stray).Should().Be("not a zip");
        output.Should().Contain("notes.zip");
        HousekeepingWorld.RowsOf(Zip).Should().HaveCount(4);
    }
}
