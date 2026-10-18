using FluentAssertions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-01 (DEF-E): <c>OnDuty.Notes</c> is free text written by users (the internal endpoint, REST v1, archive
/// import). <see cref="OnCallModel.BuildCellsForDutyType"/> used to copy it into the chip's <c>Role</c>, which
/// the calendar row partial emits as <c>style="--_role-color: {Role}"</c> — so a note could inject CSS. A chip
/// built from an on-duty must never carry the note in <c>Role</c>.
///
/// Reaches the page-model internal the same way the sibling <c>OnCallDraftOverlayRenderTests</c> does:
/// <c>BuildCellsForDutyType</c> is <c>internal</c> and the app declares InternalsVisibleTo("ShiftManager.Tests").
/// </summary>
public sealed class OnCallDutyChipTests
{
    private const int Hakam = (int)OnDutyType.Hakam;
    private static readonly DateOnly D = new(2026, 6, 15);

    private static readonly Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text)>> NoTexts = new();
    private static readonly Dictionary<(int UserId, DateOnly Date), string> NoNotes = new();

    // Sad paths from the brief: ';', '}', 'url(', quotes, Hebrew, plus a plain note and null.
    public static TheoryData<string?> NotesValues() => new()
    {
        "x; y",
        "red; outline: 4px dashed #ff0000",
        "}",
        "red}body{display:none",
        "url(https://example.invalid/x.png)",
        "\"quoted\" and 'single'",
        "הערה: מחליף את דני; חשוב",
        "#3b82f6",           // even a note that is a perfectly valid colour must not become the chip colour
        "plain note",
        "",
        null,
    };

    [Theory]
    [MemberData(nameof(NotesValues))]
    public async Task DutyChip_NeverCarriesTheNote_InRole(string? notes)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var model = BuildModel(f);
        var onDuties = new List<OnDuty>
        {
            new()
            {
                Id = 501, UserId = 7, Type = OnDutyType.Hakam, Date = D, Notes = notes,
                User = new AppUser { Id = 7, DisplayName = "Dana Levi" },
            },
        };

        var cells = model.BuildCellsForDutyType(Hakam, onDuties, NoTexts, NoNotes);

        var chip = cells[D].Assignments.Should().ContainSingle().Subject;
        chip.Role.Should().BeNull("an on-duty note is data, never a style hint");
        // Everything else about the chip is unchanged.
        chip.Id.Should().Be(501);
        chip.UserId.Should().Be(7);
        chip.Name.Should().Be("Dana Levi");
    }

    [Fact]
    public async Task EveryChipInTheCell_HasNullRole_WhenSeveralDutiesCarryNotes()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var model = BuildModel(f);
        var onDuties = new List<OnDuty>
        {
            new() { Id = 1, UserId = 1, Type = OnDutyType.Hakam, Date = D, Notes = "red; outline: 4px dashed red",
                    User = new AppUser { Id = 1, DisplayName = "A" } },
            new() { Id = 2, UserId = 2, Type = OnDutyType.Hakam, Date = D, Notes = null,
                    User = new AppUser { Id = 2, DisplayName = "B" } },
            new() { Id = 3, UserId = 3, Type = OnDutyType.Hakam, Date = D, Notes = "הערה",
                    User = new AppUser { Id = 3, DisplayName = "C" } },
        };

        var cells = model.BuildCellsForDutyType(Hakam, onDuties, NoTexts, NoNotes);

        cells[D].Assignments.Should().HaveCount(3);
        cells[D].Assignments.Should().OnlyContain(a => a.Role == null);
    }

    private static OnCallModel BuildModel(SqliteDbContextFixture f)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        return new OnCallModel(
            db: f.Db,
            onDutyService: Mock.Of<IOnDutyService>(),
            grantService: Mock.Of<IGrantService>(),
            companyContext: Mock.Of<ICompanyContext>(),
            localizer: localizer.Object,
            logger: NullLogger<OnCallModel>.Instance,
            textEntryService: Mock.Of<ICalendarTextEntryService>(),
            justiceService: Mock.Of<IJusticeService>(),
            draftDutyService: Mock.Of<IDraftDutyService>(),
            draftLifecycle: Mock.Of<IDraftLifecycle>())
        {
            StartDate = D,
            EndDate = D,
        };
    }
}
