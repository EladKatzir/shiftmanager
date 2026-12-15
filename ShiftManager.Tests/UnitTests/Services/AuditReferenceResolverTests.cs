using FluentAssertions;
using Microsoft.Extensions.Logging;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-24 (O9a, display time): old audit rows say "Assigned user 662 to shift instance 126". The resolver names those
/// references when a page of rows is displayed, with ONE batched query per kind, never rewrites a row, never touches a text
/// that already carries a name, and never throws.
/// </summary>
public sealed class AuditReferenceResolverTests : IAsyncLifetime
{
    private AuditPagesWorld _w = null!;

    public async Task InitializeAsync()
    {
        _w = await AuditPagesWorld.CreateAsync();
        var db = _w.Db;
        db.Users.AddRange(
            new AppUser { Id = 1, Email = "one@test", DisplayName = "Uno Person", CompanyId = 1, IsActive = true },
            new AppUser { Id = 12, Email = "twelve@test", DisplayName = "Twelve Person", CompanyId = 2, IsActive = true },
            new AppUser { Id = 5, Email = "five@test", DisplayName = "Trainee Five", CompanyId = 1, IsActive = true },
            new AppUser { Id = 30, Email = "html@test", DisplayName = "<b>Bold</b> \"Q\"\r\nLine", CompanyId = 1, IsActive = true });
        db.ShiftInstances.Add(new ShiftInstance { Id = 127, CompanyId = 1, ShiftTypeId = 5, WorkDate = new DateOnly(2026, 12, 16), Name = "", StaffingRequired = 1 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private AuditReferenceResolver Resolver(ILogger<AuditReferenceResolver>? log = null) => new(_w.Db, log);

    private static AuditLog Row(string description, int id = 0) => new() { Id = id, Description = description };

    private async Task<IReadOnlyList<string>> RenderAsync(params string[] descriptions)
        => await Resolver().RenderAsync(descriptions.Select((d, i) => Row(d, i + 1)).ToList(), crossDesk: true);

    [Fact]
    public async Task AMixedPage_NamesEveryKind_InTheSameOrder()
    {
        var result = await RenderAsync(
            "Assigned user 12 to shift instance 100",
            "Added trainee 5 to the roster of shift type 5",
            "Nothing to name here",
            "Assigned USER 1 to Shift Instance 127");

        result.Should().Equal(
            "Assigned Twelve Person (12) to Named Shift 2026-12-15 (100)",
            "Added Trainee Five (5) to the roster of Night Shift (5)",
            "Nothing to name here",
            "Assigned Uno Person (1) to Night Shift 2026-12-16 (127)");
    }

    [Fact]
    public async Task User1AndUser12_AreTwoDifferentPeople_NeverOnePrefixOfTheOther()
    {
        var result = await RenderAsync("Swapped user 1 with user 12 and user 1 again");

        result.Single().Should().Be("Swapped Uno Person (1) with Twelve Person (12) and Uno Person (1) again");
    }

    [Fact]
    public async Task ATextThatAlreadyCarriesAName_IsLeftAsItIs()
    {
        var result = await RenderAsync(
            "Assigned Talia Katz (618) to Morning Shift 2026-12-15 (121)",
            "Assigned user 12 (Twelve Person) to the shift",
            "Assigned user 12 to the shift");

        result.Should().Equal(
            "Assigned Talia Katz (618) to Morning Shift 2026-12-15 (121)",
            "Assigned user 12 (Twelve Person) to the shift",
            "Assigned Twelve Person (12) to the shift");
    }

    [Fact]
    public async Task APersonOrShiftThatNoLongerExists_ReadsHashIdDeleted()
    {
        var result = await RenderAsync("Assigned user 999 to shift instance 888 of shift type 777");

        result.Single().Should().Be("Assigned #999 (deleted) to #888 (deleted) of #777 (deleted)");
    }

    [Theory]
    [InlineData("superuser 5 was seen")]       // not a whole word
    [InlineData("Assigned users 5 and 12")]    // plural is not a reference
    [InlineData("user 5x is a code")]          // not a whole number
    [InlineData("the user is 5")]              // the id does not follow the word
    [InlineData("user")]                       // no id at all
    public async Task OnlyAWholeTokenIsAReference(string text)
    {
        (await RenderAsync(text)).Single().Should().Be(text);
    }

    [Fact]
    public async Task ATokenWithAHashIsResolved_TheOldMembershipRowsWriteThat()
    {
        var result = await RenderAsync("Added membership for user #5 in company #3");

        result.Single().Should().Be("Added membership for Trainee Five (5) in company #3", "company ids are not one of the four resolved kinds");
    }

    [Fact]
    public async Task ThePersonOfAnotherDesk_IsNamed_NotCalledDeleted()
    {
        // desk 1 is the viewed desk; user 12 belongs to desk 2 (the tenant filter would hide him)
        _w.Tenant.Id.Should().Be(1);

        var result = await RenderAsync("Moved user 12");

        result.Single().Should().Be("Moved Twelve Person (12)");
    }

    [Fact]
    public async Task TheResultIsPlainText_TheCallerEncodes_AndANameStaysOneLine()
    {
        var result = await RenderAsync("Edited user 30");

        result.Single().Should().Be("Edited <b>Bold</b> \"Q\" Line (30)", "no HTML encoding here (Razor encodes at render, the CSV writer quotes); a line break in a name is flattened");
    }

    // ---- one query per kind ---------------------------------------------------------------------------------------

    [Fact]
    public async Task APageThatMentionsAllThreeKindsManyTimes_CostsThreeQueries_OnePerKind()
    {
        var page = Enumerable.Range(1, 40)
            .Select(i => Row($"Assigned user {(i % 2 == 0 ? 1 : 12)} (row {i}) trainee 5 to shift instance {(i % 2 == 0 ? 100 : 127)} of shift type 5", i))
            .ToList();
        _w.Counter.Reset();

        var result = await Resolver().RenderAsync(page, crossDesk: true);

        result.Should().HaveCount(40);
        _w.Counter.Commands.Should().HaveCount(3, "one batched read for the people, one for the shift types, one for the shift instances - not one per row");
        _w.Counter.CountFor("Users").Should().Be(1);
        _w.Counter.CountFor("ShiftInstances").Should().Be(1);
    }

    [Fact]
    public async Task APageWithOnlyPeople_CostsOneQuery_AndAPageWithNoReference_CostsNone()
    {
        _w.Counter.Reset();
        await RenderAsync("user 1", "user 12", "trainee 5");
        _w.Counter.Commands.Should().HaveCount(1, "user and trainee are both people: one Users read");

        _w.Counter.Reset();
        await RenderAsync("Nothing to name", "Assigned Talia Katz (618) to Morning Shift 2026-12-15 (121)");
        _w.Counter.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEmptyPage_IsAnEmptyResult_AndNoQuery()
    {
        _w.Counter.Reset();

        var result = await Resolver().RenderAsync(new List<AuditLog>(), crossDesk: true);

        result.Should().BeEmpty();
        _w.Counter.Commands.Should().BeEmpty();
    }

    // ---- never rewrites, never throws -----------------------------------------------------------------------------

    [Fact]
    public async Task TheStoredRowsAreNotChanged_AndNothingIsTracked()
    {
        var rows = new List<AuditLog> { Row("Assigned user 12 to shift instance 100", 1) };

        await Resolver().RenderAsync(rows, crossDesk: true);

        rows[0].Description.Should().Be("Assigned user 12 to shift instance 100", "display time only: the stored text is never rewritten");
        _w.Db.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task ALookupThatFails_ShowsTheStoredText_NeverThrows_AndLogsAWarning()
    {
        var broken = _w.Db;
        await broken.DisposeAsync();
        var log = new CapturingLogger();
        var rows = new List<AuditLog> { Row("Assigned user 12 to the shift", 1) };

        var render = async () => await Resolver(log).RenderAsync(rows, crossDesk: true);
        var result = await render.Should().NotThrowAsync();

        result.Subject.Should().Equal("Assigned user 12 to the shift");
        log.Levels.Should().Contain(LogLevel.Warning);
    }

    private sealed class CapturingLogger : ILogger<AuditReferenceResolver>
    {
        public List<LogLevel> Levels { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Levels.Add(logLevel);
    }
}
