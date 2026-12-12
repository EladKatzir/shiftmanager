using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// LEG-03: the Overview / Team builder (<see cref="OverviewCalendarBuilder"/>, shared by both pages) draws the person
/// notes of the row users as 📝 badges. With the annotation switch on a badge opens the note's details, so it must say
/// WHICH entry it is (<see cref="ExcelCalendarOverlay.TextEntryIds"/>, parallel to the texts), and the grid needs the
/// scope the details are opened under — Overview and Team carry no annotation configuration of their own yet, so the
/// builder names the desk's Overview calendar (<c>overview:{desk}</c>). With the switch off: no scope, today's model.
/// </summary>
public sealed class OverviewCalendarBuilderLegacyNoteTests : IAsyncLifetime
{
    private const int Desk = 5;
    private static readonly DateOnly Start = new(2026, 12, 13);

    private SqliteConnection _connection = null!;
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await _connection.OpenAsync();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private OverviewCalendarBuilder Builder(bool switchOn,
        Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>> entries)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var companyLocalization = new Mock<ICompanyLocalizationService>();
        var textEntries = new Mock<ICalendarTextEntryService>();
        textEntries.Setup(s => s.GetOverviewNotesForCompanyAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), string>());
        textEntries.Setup(s => s.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(entries);
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        return new OverviewCalendarBuilder(_db, textEntries.Object, companyLocalization.Object, localizer.Object, feature.Object);
    }

    private static AppUser User(int id) => new()
    {
        Id = id, CompanyId = Desk, Email = $"u{id}@test.com", DisplayName = $"User {id}", Role = UserRole.Employee,
        IsActive = true, AccountType = AccountType.Standard
    };

    private static Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>> Entries() => new()
    {
        [(1, Start)] = new()
        {
            (501, "Left early", CalendarTextEntryType.QuickEntry, Desk),
            (502, "Desk note", CalendarTextEntryType.OverviewNote, Desk),   // type C: its own badge (📋), never a person note
            (503, "Dentist", CalendarTextEntryType.QuickEntry, Desk)
        },
        [(2, Start)] = new() { (504, "Gate code", CalendarTextEntryType.QuickEntry, Desk) }
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheBadges_CarryTheIdsOfTheirEntries_InTheOrderOfTheTexts(bool switchOn)
    {
        var vm = await Builder(switchOn, Entries()).BuildAsync(Desk, new[] { User(1), User(2) }, Start, Start.AddDays(6), "week", canEditNotes: false);

        var first = vm.Rows[0].Cells[Start].Overlay!;
        first.TextEntryTexts.Should().Equal("Left early", "Dentist");
        first.TextEntryIds.Should().Equal(new[] { 501, 503 }, "the OverviewNote entry is not a person note and has no badge here");
        var second = vm.Rows[1].Cells[Start].Overlay!;
        second.TextEntryTexts.Should().Equal("Gate code");
        second.TextEntryIds.Should().Equal(new[] { 504 });
    }

    [Fact]
    public async Task WithTheSwitchOn_TheGridNamesTheDesksOverviewAsTheScopeOfItsPersonNotes()
    {
        var vm = await Builder(true, Entries()).BuildAsync(Desk, new[] { User(1) }, Start, Start.AddDays(6), "week", canEditNotes: false);

        vm.LegacyNoteScopeKey.Should().Be("overview:5");
        vm.AnnotationConfig.Should().BeNull("OV-01 / TM-01 own the Overview / Team annotation configuration, not LEG-03");
        vm.LegacyNotesEnabled.Should().BeFalse("only the grid component decides it, per render");
    }

    [Fact]
    public async Task WithTheSwitchOff_TheModelIsTodays_NoScope()
    {
        var vm = await Builder(false, Entries()).BuildAsync(Desk, new[] { User(1) }, Start, Start.AddDays(6), "week", canEditNotes: false);

        vm.LegacyNoteScopeKey.Should().BeNull();
        vm.LegacyNotesEnabled.Should().BeFalse();
    }
}
