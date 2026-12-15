using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Services.Housekeeping;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// The Owner Housekeeping page on top of a <see cref="HousekeepingWorld"/>: the real archiver, the real job as the runner, the real resx
/// localizer, a mocked audit service (to read what was audited) and a disk-space fake.
/// </summary>
public sealed class HousekeepingPageKit : IAsyncDisposable
{
    private HousekeepingPageKit(
        HousekeepingWorld world, HousekeepingModel page, Mock<IAuditLogService> audit, List<AuditEntry> audited, Mock<IDiskSpace> disk, DataHousekeepingJob job, string databaseFile, string backupsDir)
    {
        World = world;
        Audited = audited;
        Page = page;
        Audit = audit;
        Disk = disk;
        Job = job;
        DatabaseFile = databaseFile;
        BackupsDir = backupsDir;
    }

    public HousekeepingWorld World { get; }

    public HousekeepingModel Page { get; }

    public Mock<IAuditLogService> Audit { get; }

    public Mock<IDiskSpace> Disk { get; }

    public DataHousekeepingJob Job { get; }

    public string DatabaseFile { get; }

    public string BackupsDir { get; }

    /// <summary>Every <see cref="AuditEntry"/> the page wrote as the signed-in user, in order.</summary>
    public List<AuditEntry> Audited { get; }

    public static async Task<HousekeepingPageKit> CreateAsync(DateTime? nowUtc = null, Dictionary<string, string?>? config = null)
    {
        var world = await HousekeepingWorld.CreateAsync(nowUtc, config);

        var databaseFile = Path.Combine(world.Root, "app.db");
        File.WriteAllBytes(databaseFile, new byte[4096]);
        var backupsDir = Path.Combine(world.Root, "Backups");
        Directory.CreateDirectory(backupsDir);
        world.Configuration["ConnectionStrings:Default"] = "Data Source=" + databaseFile;
        world.Configuration["Backup:Directory"] = backupsDir;

        var audit = new Mock<IAuditLogService>();
        var entries = new List<AuditEntry>();
        audit.Setup(a => a.LogAsync(It.IsAny<AuditEntry>())).Callback<AuditEntry>(entries.Add).Returns(Task.CompletedTask);

        var disk = new Mock<IDiskSpace>();
        disk.Setup(d => d.GetFreeBytes(It.IsAny<string>())).Returns(123_456_789L);

        var job = world.NewJob();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "test")),
        };
        var page = new HousekeepingModel(
            job, world.NewArchiver(), world.Settings, audit.Object, world.Fixture.Db, world.Configuration, disk.Object,
            BlueprintsPageKit.RealLocalizer(), NullLogger<HousekeepingModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>()),
        };

        return new HousekeepingPageKit(world, page, audit, entries, disk, job, databaseFile, backupsDir);
    }

    public string Message(string key) => Page.TempData[key]?.ToString() ?? string.Empty;

    public async ValueTask DisposeAsync() => await World.DisposeAsync();
}
