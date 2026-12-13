using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// SEC-1 (section D): what the Team page itself puts in front of a Team-only viewer. The page is the REAL <see cref="TeamModel"/>
/// over the real world, the real <see cref="OverviewCalendarBuilder"/> and the real text-entry service, with the annotations
/// switch ON (so the legacy-note scope is set, as in the app). Every person the page builds a row for is a person the Team page
/// lists, and nothing about a person it does not list (the row, the 📝 chip and its text, the Overview note) is in the model the
/// grid renders from. The union of the rows over every job type of the molecule is the very set
/// <see cref="ITeamProjectionRoster"/> lists, which is what makes the endpoint gate and the page agree.
///
/// <para>The grid has no annotation layer of Overview or Team rows yet (OV-01 / TM-01: <c>CalendarAnnotationGridBuilder</c> reads
/// only Shifts, Chores and On-Duty rows), so the page carries no Free Text or Cell Note of anyone; this test would catch the
/// day a roster-wide read is added.</para>
/// </summary>
public sealed class TeamProjectionTeamPageMarkupTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;

    private static readonly int[] Listed = { W.Alice, W.Carol };
    private static readonly int[] Hidden = { W.Ina, W.Rina, W.Mila, W.Bob };

    private W _world = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
        foreach (var person in Listed.Concat(Hidden))
        {
            Seed(person, CalendarTextEntryType.QuickEntry, "CHIP-SECRET-" + person);
            Seed(person, CalendarTextEntryType.OverviewNote, "OVNOTE-SECRET-" + person);
        }
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private void Seed(int person, CalendarTextEntryType type, string text)
    {
        _world.Db.CalendarTextEntries.Add(new CalendarTextEntry
        {
            UserId = person, Date = W.D, Text = text, CompanyId = W.HomeDeskOf(person), CreatedByUserId = W.Carol,
            CreatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc), EntryType = type
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer;
    }

    /// <summary>The Team page for the viewer, Desk1 and one job type, as the app builds it.</summary>
    private static async Task<TeamModel> TeamPageAsync(W.Caller caller, int jobTypeId)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(true);
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        var localizer = Localizer();
        var builder = new OverviewCalendarBuilder(caller.Db, new CalendarTextEntryService(caller.Db), names.Object,
            localizer.Object, feature.Object);
        var desks = new DeskTeamViewService(caller.Db, caller.Tenant, new HttpContextAccessor { HttpContext = caller.Http });
        var model = new TeamModel(caller.Db, caller.Grants, W.JobTypes(caller.Db), caller.Tenant, builder, desks,
            localizer.Object, NullLogger<TeamModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = caller.Http },
            SelectedCompanyId = W.Desk1,
            SelectedJobTypeId = jobTypeId,
            Start = W.D.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ViewMode = "week"
        };
        await model.OnGetAsync();
        return model;
    }

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        MaxDepth = 256
    };

    private static string Serialize(object model) => JsonSerializer.Serialize(model, SerializerOptions);

    private async Task<List<int>> JobTypeIdsAsync() =>
        (await W.JobTypes(_world.Db).GetJobTypesForMoleculeAsync(W.Molecule1)).Select(j => j.Id).ToList();

    [Fact]
    public async Task TheTeamPage_NeverBuildsARowNorShowsAnyTextOfAPersonItDoesNotList()
    {
        var jobTypes = await JobTypeIdsAsync();
        jobTypes.Should().NotBeEmpty();
        var rowPeople = new HashSet<int>();
        var everything = new System.Text.StringBuilder();

        foreach (var jobTypeId in jobTypes)
        {
            using var caller = _world.As(TeamViewer);
            var page = await TeamPageAsync(caller, jobTypeId);

            page.SelectedCompanyId.Should().Be(W.Desk1);
            page.SelectedJobTypeId.Should().Be(jobTypeId, "the page offers every job type of the desk's molecule");
            // Review m4: the real parity with the Team page - the job types IT offers for the desk are exactly the set looped over
            // here (and the gate uses), not a set this test derived on its own.
            page.AvailableJobTypes.Select(j => j.Id).Should().BeEquivalentTo(jobTypes, "the picker of the Team page is the molecule's job types");
            foreach (var row in page.CalendarData.Rows)
                rowPeople.Add(int.Parse(row.Id["user-".Length..], System.Globalization.CultureInfo.InvariantCulture));
            everything.Append(Serialize(page.CalendarData));
            everything.Append(Serialize(page.Users.Select(u => new { u.Id, u.DisplayName })));
        }

        // What the Team page lists for the desk, by its own predicate (the world's personas are Desk1 people too).
        // SECURITY-AUDITED: SAFE — test-only read, the Team page's own predicate over the desk and the molecule's job types.
        var expected = await CalendarRosterQueries.UsersForTeam(_world.Db.Users.IgnoreQueryFilters(), W.Desk1, jobTypes)
            .Select(u => u.Id).ToListAsync();
        expected.Should().Contain(Listed).And.NotContain(Hidden, "the premise");
        rowPeople.Should().BeEquivalentTo(expected, "a row is built for exactly the people the Team page lists, and for nobody else");
        rowPeople.Should().Contain(Listed).And.NotContain(Hidden);

        var text = everything.ToString();
        text.Should().Contain("CHIP-SECRET-" + W.Alice, "the positive control: the 📝 chip text of a listed person is in the model");
        foreach (var hidden in Hidden)
        {
            text.Should().NotContain("CHIP-SECRET-" + hidden, $"the legacy chip text of user {hidden}")
                .And.NotContain("OVNOTE-SECRET-" + hidden, $"the Overview note of user {hidden}")
                .And.NotContain($"user-{hidden}\"", $"a row of user {hidden}");
        }
    }

    [Fact]
    public async Task TheTeamPagesPeople_AreExactlyThePeopleTheEndpointGateLists()
    {
        var jobTypes = await JobTypeIdsAsync();
        var onThePage = new HashSet<int>();
        foreach (var jobTypeId in jobTypes)
        {
            using var caller = _world.As(TeamViewer);
            var page = await TeamPageAsync(caller, jobTypeId);
            onThePage.UnionWith(page.Users.Select(u => u.Id));
        }

        using var gateCaller = _world.As(TeamViewer);
        var context = await W.Resolver(gateCaller).ResolveAsync(H.OverviewDesk1.ScopeKey, TeamViewer);
        context.ReadOnlyReason.Should().Be(CalendarReadOnlyReason.TeamProjection);
        var roster = new TeamProjectionRoster(gateCaller.Db, W.JobTypes(gateCaller.Db));

        var listed = await roster.ListedPeopleAsync(context, H.OverviewDesk1);

        listed.Should().NotBeNull();
        listed!.Should().BeEquivalentTo(onThePage, "the gate narrows to exactly the people the Team page shows, over every job type");
        listed.Should().Contain(Listed).And.NotContain(Hidden);
    }
}
