using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-23: the write-time lookup that gives an audit call site the "name (id)" of a person, a desk or a shift instance it only
/// holds the id of. One query per call, never throws (an audit text is a courtesy, the action it describes is done), and sees
/// people and desks of other desks than the viewed one (the tenant filter would hide them).
/// </summary>
public sealed class AuditNameLookupTests : IAsyncLifetime
{
    private readonly Tenant _tenant = new() { Id = 1 };
    private SqliteDbContextFixture _fx = null!;

    public async Task InitializeAsync()
    {
        _fx = await SqliteDbContextFixture.CreateAsync(_tenant);
        var db = _fx.Db;
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = 1, Name = "Desk One", Slug = "d1", DisplayName = "Desk One Display", MoleculeId = 1 },
            new Company { Id = 2, Name = "Desk Two", Slug = "d2", DisplayName = "  ", MoleculeId = 1 });
        db.Users.AddRange(
            new AppUser { Id = 10, Email = "a@test", DisplayName = "Alef Person", CompanyId = 1, IsActive = true },
            new AppUser { Id = 20, Email = "b@test", DisplayName = "Bet\r\nPerson", CompanyId = 2, IsActive = true });
        db.ShiftTypes.Add(new ShiftType { Id = 5, Key = ShiftType.KEY_NIGHT, Start = new TimeOnly(22, 0), End = new TimeOnly(6, 0), MoleculeId = 1, CompanyId = 1 });
        db.ShiftInstances.AddRange(
            new ShiftInstance { Id = 100, CompanyId = 1, ShiftTypeId = 5, WorkDate = new DateOnly(2026, 12, 15), Name = "Named Shift", StaffingRequired = 1 },
            new ShiftInstance { Id = 101, CompanyId = 1, ShiftTypeId = 5, WorkDate = new DateOnly(2026, 12, 16), Name = "", StaffingRequired = 1 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _fx.DisposeAsync();

    [Fact]
    public async Task Person_IsNameAndId_EvenOnAnotherDesk_AndOneLine()
    {
        (await AuditNameLookup.PersonAsync(_fx.Db, 10)).Should().Be("Alef Person (10)");
        (await AuditNameLookup.PersonAsync(_fx.Db, 20)).Should().Be("Bet Person (20)", "a person of another desk is named too, as one line");
    }

    [Fact]
    public async Task Person_WhoDoesNotExist_IsMarkedDeleted()
        => (await AuditNameLookup.PersonAsync(_fx.Db, 999)).Should().Be("#999 (deleted)");

    [Fact]
    public async Task Desk_IsItsDisplayName_FallsBackToItsName_AndIsMarkedDeletedWhenGone()
    {
        (await AuditNameLookup.DeskAsync(_fx.Db, 1)).Should().Be("Desk One Display (1)");
        (await AuditNameLookup.DeskAsync(_fx.Db, 2)).Should().Be("Desk Two (2)");
        (await AuditNameLookup.DeskAsync(_fx.Db, 77)).Should().Be("#77 (deleted)");
    }

    [Fact]
    public async Task Instance_IsItsNameDateAndId_FallsBackToTheShiftTypeName_AndIsMarkedDeletedWhenGone()
    {
        (await AuditNameLookup.InstanceAsync(_fx.Db, 100)).Should().Be("Named Shift 2026-12-15 (100)");
        (await AuditNameLookup.InstanceAsync(_fx.Db, 101)).Should().Be("Night Shift 2026-12-16 (101)");
        (await AuditNameLookup.InstanceAsync(_fx.Db, 555)).Should().Be("#555 (deleted)");
    }

    [Fact]
    public async Task Molecule_IsItsDisplayName_FallsBackToItsName_AndIsMarkedDeletedWhenGone()
    {
        (await AuditNameLookup.MoleculeAsync(_fx.Db, 1)).Should().Be("M (1)");
        (await AuditNameLookup.MoleculeAsync(_fx.Db, 88)).Should().Be("#88 (deleted)");
    }

    [Fact]
    public async Task TheServiceProviderOverloads_OpenAScope_AndNameTheSubject()
    {
        var services = new ServiceCollection().AddSingleton(_fx.Db).BuildServiceProvider();

        (await AuditNameLookup.PersonAsync(services, 10)).Should().Be("Alef Person (10)");
        (await AuditNameLookup.DeskAsync(services, 1)).Should().Be("Desk One Display (1)");
        (await AuditNameLookup.MoleculeAsync(services, 1)).Should().Be("M (1)");
        (await AuditNameLookup.PersonAsync(services, 999)).Should().Be("#999 (deleted)");
    }

    [Fact]
    public async Task TheServiceProviderOverloads_WithNoServicesOrNoContext_NeverThrow_AndReturnTheBareId()
    {
        var empty = new ServiceCollection().BuildServiceProvider();

        (await AuditNameLookup.PersonAsync((IServiceProvider?)null, 10)).Should().Be("#10");
        (await AuditNameLookup.DeskAsync((IServiceProvider?)null, 1)).Should().Be("#1");
        (await AuditNameLookup.MoleculeAsync((IServiceProvider?)null, 1)).Should().Be("#1");
        (await AuditNameLookup.PersonAsync(empty, 10)).Should().Be("#10");
        (await AuditNameLookup.DeskAsync(empty, 1)).Should().Be("#1");
        (await AuditNameLookup.MoleculeAsync(empty, 1)).Should().Be("#1");
    }

    [Fact]
    public async Task TheServiceProviderOverloads_WhoseContextCannotBeBuilt_NeverThrow_ReturnTheBareId_AndLogAWarning()
    {
        var broken = new ServiceCollection()
            .AddScoped<AppDbContext>(_ => throw new InvalidOperationException("no database"))
            .BuildServiceProvider();
        var log = new CapturingLogger();

        (await AuditNameLookup.PersonAsync(broken, 10, log)).Should().Be("#10");
        log.Levels.Should().Contain(LogLevel.Warning);
    }

    [Fact]
    public async Task ALookupThatFails_NeverThrows_ReturnsTheBareId_AndLogsAWarning()
    {
        var db = _fx.CreateContext();
        await db.DisposeAsync();
        var log = new CapturingLogger();

        var person = async () => await AuditNameLookup.PersonAsync(db, 10, log);
        var text = await person.Should().NotThrowAsync();

        text.Subject.Should().Be("#10", "the id is all that is known; it is not claimed to be deleted");
        log.Levels.Should().Contain(LogLevel.Warning);
    }

    [Fact]
    public async Task ALookup_ReadsAProjection_AndTracksNothing()
    {
        (await AuditNameLookup.PersonAsync(_fx.Db, 10)).Should().Be("Alef Person (10)");
        (await AuditNameLookup.DeskAsync(_fx.Db, 1)).Should().Be("Desk One Display (1)");
        (await AuditNameLookup.InstanceAsync(_fx.Db, 100)).Should().Be("Named Shift 2026-12-15 (100)");

        _fx.Db.ChangeTracker.Entries().Should().BeEmpty("the lookups must not leave entities in the caller's change tracker (that would make the audit call 'have pending work')");
    }

    private sealed class Tenant : ITenantResolver
    {
        public int Id;
        public int GetCurrentTenantId() => Id;
        public void SetCurrentTenantId(int companyId) => Id = companyId;
        public bool HasTenant() => true;
        public int? GetDirectorSelectedMoleculeId() => null;
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<LogLevel> Levels { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Levels.Add(logLevel);
    }
}
