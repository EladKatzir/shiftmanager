using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// SEC-1: a Team projection (an Overview desk the viewer reaches only through the Team page) shows the viewer exactly the
/// people the Team page lists: the ACTIVE Standard accounts of the desk whose job type is one of the desk's molecule's. Every
/// annotation endpoint that takes a person (a target id, or a note / legacy note that sits on one) must therefore treat a
/// person the Team page does not list EXACTLY as an unknown id: same status, same raw body, same content type, same headers.
///
/// <para>The viewer is <see cref="TeamViewer"/>, a Director of Desk2: Desk1's Overview is a read-only Team projection for them.
/// The people: <see cref="W.Alice"/> and <see cref="W.Carol"/> are listed (two different job types of the molecule);
/// <see cref="W.Ina"/> is inactive, <see cref="W.Rina"/> has no job type, <see cref="W.Mila"/> is a Mil account and
/// <see cref="W.Bob"/> belongs to Desk2: all four are hidden. <see cref="Nobody"/> does not exist.</para>
///
/// <para>Each hidden person (and Alice and Carol) carries a Free Text, a note and a legacy text entry, each with a text that
/// names its owner, so a leak is visible as that text in a response. GET Cell and GET CellFragment answer an unknown person
/// with an EMPTY cell (200), so a hidden person must read as an empty cell; the id-driven reads (note history, legacy note) and
/// writes answer an unknown id with 404, so a hidden person's note must read as 404. The body of GET Cell echoes the target
/// the caller itself asked for; the comparisons blank that one echo.</para>
/// </summary>
public sealed class TeamProjectionReadGateTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;   // active desk Desk2: Desk1 is a Team projection
    private const int DeskMember = W.PEmployee;            // Desk1's own viewer: a writable Overview
    private const int Nobody = 987654;

    private static readonly CalendarRef Desk1 = H.OverviewDesk1;
    private static readonly int[] Listed = { W.Alice, W.Carol };
    private static readonly int[] Hidden = { W.Ina, W.Rina, W.Mila, W.Bob };

    private H _h = null!;
    private W World => _h.World;

    private readonly Dictionary<int, int> _noteOf = new();
    private readonly Dictionary<int, int> _entryOf = new();

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        foreach (var person in Listed.Concat(Hidden))
        {
            var anchor = H.Person(Desk1, person);
            await _h.SaveFreeTextAsync(anchor, FreeTextOf(person), 0, W.PEmployee);
            _noteOf[person] = await _h.CreateNoteAsync(anchor, NoteOf(person), W.PEmployee);
            _entryOf[person] = Entry(person, EntryOf(person));
        }
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static string FreeTextOf(int person) => "FT-SECRET-" + person.ToString(CultureInfo.InvariantCulture);

    private static string NoteOf(int person) => "NOTE-SECRET-" + person.ToString(CultureInfo.InvariantCulture);

    private static string EntryOf(int person) => "LEGACY-SECRET-" + person.ToString(CultureInfo.InvariantCulture);

    private int Entry(int subject, string text)
    {
        var entry = new CalendarTextEntry
        {
            UserId = subject, Date = W.D, Text = text, CompanyId = W.HomeDeskOf(subject), CreatedByUserId = W.Carol,
            CreatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc), EntryType = CalendarTextEntryType.QuickEntry
        };
        World.Db.CalendarTextEntries.Add(entry);
        World.Db.SaveChanges();
        World.Db.ChangeTracker.Clear();
        return entry.Id;
    }

    // ---- one probe = everything a caller can observe of a response ----------------------------------------------------------------

    /// <summary>Status, content type, the raw body and every response header the endpoint set.</summary>
    private sealed record Probe(int Status, string? ContentType, string Body, string Headers)
    {
        /// <summary>The same probe with the caller's own echo of <paramref name="target"/> blanked (<c>"target":N</c>, <c>user-N</c>).</summary>
        public Probe WithoutEchoOf(int target)
        {
            var id = target.ToString(CultureInfo.InvariantCulture);
            var body = Regex.Replace(Body, "\"target\":" + id + "(?!\\d)", "\"target\":0");
            body = Regex.Replace(body, "user-" + id + "(?!\\d)", "user-0");
            return this with { Body = body };
        }
    }

    private static Probe Describe(IActionResult result, IHeaderDictionary headers) => new(
        H.StatusOf(result),
        (result as JsonResult)?.ContentType,
        result is JsonResult ? H.JsonOf(result).GetRawText() : string.Empty,
        string.Join("|", headers.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => h.Key + "=" + h.Value)));

    private async Task<Probe> GetAsync<TModel>(int userId, string query, Func<AnnotationEndpointServices, TModel> make,
        Func<TModel, Task<IActionResult>> handler, int? switchedDesk = null) where TModel : PageModel
    {
        using var caller = World.As(userId, switchedDesk);
        caller.Http.Request.Method = "GET";
        caller.Http.Request.QueryString = new QueryString(query);
        var page = make(_h.ServicesFor(caller));
        page.PageContext = new PageContext { HttpContext = caller.Http };
        var result = await handler(page);
        return Describe(result, caller.Http.Response.Headers);
    }

    private async Task<Probe> PostAsync<TModel>(int userId, object body, Func<AnnotationEndpointServices, TModel> make,
        Func<TModel, Task<IActionResult>> handler) where TModel : PageModel
    {
        using var caller = World.As(userId);
        caller.Http.Request.Method = "POST";
        caller.Http.Request.ContentType = "application/json";
        caller.Http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body)));
        var page = make(_h.ServicesFor(caller));
        page.PageContext = new PageContext { HttpContext = caller.Http };
        var result = await handler(page);
        return Describe(result, caller.Http.Response.Headers);
    }

    private Task<Probe> CellAsync(int viewer, int person) =>
        GetAsync(viewer, H.CellQuery(H.Person(Desk1, person)), s => new CellModel(s), p => p.OnGetAsync());

    private Task<Probe> FreeTextHistoryAsync(int viewer, int person) =>
        GetAsync(viewer, H.CellQuery(H.Person(Desk1, person)), s => new FreeTextHistoryModel(s), p => p.OnGetAsync());

    private Task<Probe> NoteHistoryAsync(int viewer, int noteId) =>
        GetAsync(viewer, "?noteId=" + noteId.ToString(CultureInfo.InvariantCulture), s => new NoteHistoryModel(s), p => p.OnGetAsync());

    private Task<Probe> RangeAsync(int viewer) =>
        GetAsync(viewer, "?scope=overview%3A1&from=2026-12-13&to=2026-12-19", s => new RangeModel(s), p => p.OnGetAsync());

    private Task<Probe> LegacyAsync(int viewer, int entryId) =>
        GetAsync(viewer, "?type=B&id=" + entryId.ToString(CultureInfo.InvariantCulture) + "&scope=overview%3A1",
            LegacyNoteTypeBEndpointTests.Make, p => p.OnGetAsync());

    private static JsonElement Json(Probe probe) => JsonDocument.Parse(probe.Body).RootElement.Clone();

    // ---- GET Cell ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Ina)]      // inactive
    [InlineData(W.Rina)]     // no job type
    [InlineData(W.Mila)]     // a Mil account
    [InlineData(W.Bob)]      // another desk's person
    public async Task GetCell_ATeamViewer_ReadsAHiddenPerson_ExactlyAsAnUnknownId(int hidden)
    {
        var unknown = (await CellAsync(TeamViewer, Nobody)).WithoutEchoOf(Nobody);
        unknown.Status.Should().Be(200, "the premise: GET Cell answers an unknown person with an empty cell");

        var probe = await CellAsync(TeamViewer, hidden);

        probe.Body.Should().NotContain(FreeTextOf(hidden)).And.NotContain(NoteOf(hidden), "a person the Team page does not list has no cell for this viewer");
        probe.WithoutEchoOf(hidden).Should().Be(unknown, "status, body, content type and headers must not tell a hidden person from nobody");
    }

    [Fact]
    public async Task GetCell_ATeamViewer_ReadsAPersonWhoseJobTypeIsOfAnotherMolecule_ExactlyAsAnUnknownId()
    {
        // The Team page offers the job types of the desk's molecule; Carol now holds one of another Project's molecule.
        World.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.Carol).JobTypeId = W.P2Job;
        await World.Db.SaveChangesAsync();
        World.Db.ChangeTracker.Clear();
        var unknown = (await CellAsync(TeamViewer, Nobody)).WithoutEchoOf(Nobody);

        var probe = await CellAsync(TeamViewer, W.Carol);

        probe.Body.Should().NotContain(FreeTextOf(W.Carol)).And.NotContain(NoteOf(W.Carol));
        probe.WithoutEchoOf(W.Carol).Should().Be(unknown);
    }

    [Theory]
    [InlineData(W.Alice)]
    [InlineData(W.Carol)]    // a different job type of the same molecule: the Team page offers it
    public async Task GetCell_ATeamViewer_StillReadsAListedPerson(int listed)
    {
        var probe = await CellAsync(TeamViewer, listed);

        probe.Status.Should().Be(200);
        var json = Json(probe);
        json.GetProperty("freeText").GetProperty("text").GetString().Should().Be(FreeTextOf(listed));
        json.GetProperty("notes").EnumerateArray().Single().GetProperty("text").GetString().Should().Be(NoteOf(listed));
        json.GetProperty("permissions").GetProperty("canAddNote").GetBoolean().Should().BeFalse("a Team projection stays read-only");
    }

    [Theory]
    [InlineData(DeskMember, W.Ina)]
    [InlineData(DeskMember, W.Rina)]
    [InlineData(W.PLead, W.Ina)]
    [InlineData(W.PLead, W.Rina)]
    public async Task GetCell_TheDesksOwnViewers_StillReadInactiveAndJobTypelessMembers(int viewer, int member)
    {
        var probe = await CellAsync(viewer, member);

        probe.Status.Should().Be(200);
        Json(probe).GetProperty("freeText").GetProperty("text").GetString().Should().Be(FreeTextOf(member),
            "only a Team PROJECTION is narrowed to the Team page's people; the desk's own Overview lists inactive members on request");
        Json(probe).GetProperty("notes").EnumerateArray().Should().ContainSingle();
    }

    // ---- GET FreeTextHistory ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    [InlineData(W.Mila)]
    [InlineData(W.Bob)]
    public async Task GetFreeTextHistory_ATeamViewer_ReadsAHiddenPerson_ExactlyAsAnUnknownId(int hidden)
    {
        var unknown = await FreeTextHistoryAsync(TeamViewer, Nobody);
        unknown.Status.Should().Be(200);
        unknown.Body.Should().Be("[]");

        var probe = await FreeTextHistoryAsync(TeamViewer, hidden);

        probe.Body.Should().NotContain(FreeTextOf(hidden));
        probe.Should().Be(unknown);
    }

    [Fact]
    public async Task GetFreeTextHistory_ATeamViewer_StillReadsAListedPerson_AndTheDesksOwnViewerAnyMember()
    {
        (await FreeTextHistoryAsync(TeamViewer, W.Alice)).Body.Should().Contain(FreeTextOf(W.Alice));
        (await FreeTextHistoryAsync(DeskMember, W.Ina)).Body.Should().Contain(FreeTextOf(W.Ina));
        (await FreeTextHistoryAsync(DeskMember, W.Rina)).Body.Should().Contain(FreeTextOf(W.Rina));
    }

    // ---- GET NoteHistory ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    [InlineData(W.Mila)]
    [InlineData(W.Bob)]
    public async Task GetNoteHistory_ATeamViewer_ReadsAHiddenPersonsNote_ExactlyAsAnUnknownNoteId(int hidden)
    {
        var unknown = await NoteHistoryAsync(TeamViewer, Nobody);
        unknown.Status.Should().Be(404);

        var probe = await NoteHistoryAsync(TeamViewer, _noteOf[hidden]);

        probe.Body.Should().NotContain(NoteOf(hidden));
        probe.Should().Be(unknown);
    }

    [Fact]
    public async Task GetNoteHistory_ATeamViewer_StillReadsAListedPersonsNote_AndTheDesksOwnViewerAnyMembers()
    {
        var listed = await NoteHistoryAsync(TeamViewer, _noteOf[W.Alice]);
        listed.Status.Should().Be(200);
        listed.Body.Should().Contain(NoteOf(W.Alice));
        (await NoteHistoryAsync(DeskMember, _noteOf[W.Ina])).Body.Should().Contain(NoteOf(W.Ina));
        (await NoteHistoryAsync(DeskMember, _noteOf[W.Rina])).Body.Should().Contain(NoteOf(W.Rina));
    }

    // ---- GET Range -----------------------------------------------------------------------------------------------------------------

    private static List<int> PersonTargets(Probe probe) => Json(probe).GetProperty("cells").EnumerateArray()
        .Where(c => c.GetProperty("kind").GetString() == "person").Select(c => c.GetProperty("target").GetInt32()).OrderBy(t => t).ToList();

    [Fact]
    public async Task GetRange_ATeamViewer_IsGivenTheCellsOfTheListedPeopleOnly()
    {
        var probe = await RangeAsync(TeamViewer);

        probe.Status.Should().Be(200);
        PersonTargets(probe).Should().Equal(new[] { W.Alice, W.Carol }.OrderBy(t => t),
            "a person the Team page does not list has no cell in the range, as a person with nothing stored has none");
        foreach (var hidden in Hidden)
            probe.Body.Should().NotContain(FreeTextOf(hidden)).And.NotContain("FT-SECRET-" + hidden);
    }

    [Fact]
    public async Task GetRange_ATeamViewer_StillGetsTheDeskLevelCells_AndTheDesksOwnViewerEveryMember()
    {
        await _h.SaveFreeTextAsync(H.Header(Desk1), "DESK-HEADER", 0, W.PEmployee);

        (await RangeAsync(TeamViewer)).Body.Should().Contain("DESK-HEADER", "only PERSON cells of hidden people are withheld");
        PersonTargets(await RangeAsync(DeskMember)).Should().Contain(new[] { W.Alice, W.Carol, W.Ina, W.Rina });
    }

    // ---- GET LegacyNote type B -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    public async Task GetLegacyNote_ATeamViewer_ReadsAHiddenMembersNote_ExactlyAsAnUnknownId(int hidden)
    {
        var unknown = await LegacyAsync(TeamViewer, Nobody);
        unknown.Status.Should().Be(404);

        var probe = await LegacyAsync(TeamViewer, _entryOf[hidden]);

        probe.Body.Should().NotContain(EntryOf(hidden)).And.NotContain("User");
        probe.Should().Be(unknown, "no name, no text, no author, and the same status, content type and headers");
    }

    [Fact]
    public async Task GetLegacyNote_ATeamViewer_ReadsANoteOfAMemberWhoseJobTypeIsOfAnotherMolecule_ExactlyAsAnUnknownId()
    {
        World.Db.Users.IgnoreQueryFilters().Single(u => u.Id == W.Carol).JobTypeId = W.P2Job;
        await World.Db.SaveChangesAsync();
        World.Db.ChangeTracker.Clear();

        var probe = await LegacyAsync(TeamViewer, _entryOf[W.Carol]);

        probe.Should().Be(await LegacyAsync(TeamViewer, Nobody));
    }

    [Theory]
    [InlineData(W.Mila)]     // a Mil account: no Overview row, so no details for anyone
    [InlineData(W.Bob)]      // another desk's person
    public async Task GetLegacyNote_ATeamViewer_ReadsANoteOfAPersonWhoIsNoRowOfTheDeskAtAll_As404Too(int person)
    {
        (await LegacyAsync(TeamViewer, _entryOf[person])).Should().Be(await LegacyAsync(TeamViewer, Nobody));
    }

    [Theory]
    [InlineData(W.Alice)]
    [InlineData(W.Carol)]
    public async Task GetLegacyNote_ATeamViewer_StillReadsAListedMembersNote(int listed)
    {
        var probe = await LegacyAsync(TeamViewer, _entryOf[listed]);

        probe.Status.Should().Be(200);
        var json = Json(probe);
        json.GetProperty("text").GetString().Should().Be(EntryOf(listed));
        json.GetProperty("subject").GetProperty("id").GetInt32().Should().Be(listed);
    }

    [Theory]
    [InlineData(DeskMember, W.Ina)]
    [InlineData(DeskMember, W.Rina)]
    [InlineData(W.PLead, W.Ina)]
    [InlineData(W.PLead, W.Rina)]
    public async Task GetLegacyNote_TheDesksOwnViewers_StillReadInactiveAndJobTypelessMembersNotes(int viewer, int member)
    {
        var probe = await LegacyAsync(viewer, _entryOf[member]);

        probe.Status.Should().Be(200);
        Json(probe).GetProperty("text").GetString().Should().Be(EntryOf(member));
    }

    // ---- the id-driven WRITES: a hidden person's note is no note to a Team viewer ---------------------------------------------------

    private Task<Probe> EditAsync(int viewer, int noteId) =>
        PostAsync(viewer, new { noteId, text = "changed", baseVersion = 1 }, s => new NoteEditModel(s), p => p.OnPostAsync());

    private Task<Probe> DeleteAsync(int viewer, int noteId) =>
        PostAsync(viewer, new { noteId }, s => new NoteDeleteModel(s), p => p.OnPostAsync());

    private Task<Probe> RestoreAsync(int viewer, int noteId) =>
        PostAsync(viewer, new { noteId, version = 1, baseVersion = 1 }, s => new NoteRestoreModel(s), p => p.OnPostAsync());

    public static IEnumerable<object[]> NoteWrites()
    {
        yield return new object[] { "edit" };
        yield return new object[] { "delete" };
        yield return new object[] { "restore" };
    }

    private Task<Probe> WriteAsync(string write, int viewer, int noteId) => write switch
    {
        "edit" => EditAsync(viewer, noteId),
        "delete" => DeleteAsync(viewer, noteId),
        _ => RestoreAsync(viewer, noteId)
    };

    [Theory]
    [MemberData(nameof(NoteWrites))]
    public async Task ANoteWrite_ByATeamViewer_OnAHiddenPersonsNote_IsExactlyAnUnknownNoteId(string write)
    {
        var unknown = await WriteAsync(write, TeamViewer, Nobody);
        unknown.Status.Should().Be(404);

        foreach (var hidden in Hidden)
        {
            (await WriteAsync(write, TeamViewer, _noteOf[hidden])).Should().Be(unknown, $"{write} on the note of user {hidden}");
        }
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    [Theory]
    [MemberData(nameof(NoteWrites))]
    public async Task ANoteWrite_ByATeamViewer_OnAListedPersonsNote_IsStillRefusedAsReadOnly(string write)
    {
        foreach (var listed in Listed)
        {
            var probe = await WriteAsync(write, TeamViewer, _noteOf[listed]);

            probe.Status.Should().Be(403, "a Team projection is readable and never writable");
        }
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    // ---- the anchor-driven WRITES: a Team projection takes none, whoever the person is -----------------------------------------------

    [Fact]
    public async Task EveryAnchorDrivenWrite_OnATeamProjection_IsTheSame403_ForAListedPerson_AHiddenOne_AndNobody()
    {
        var notesBefore = await _h.NoteCountAsync();
        var textsBefore = await _h.FreeTextCountAsync();
        var ids = new[] { W.Alice, W.Ina, Nobody };

        async Task<Probe[]> AllAsync(Func<int, Task<Probe>> write)
        {
            var probes = new List<Probe>();
            foreach (var id in ids)
                probes.Add(await write(id));
            return probes.ToArray();
        }

        var note = await AllAsync(id => PostAsync(TeamViewer, new { scope = "overview:1", kind = "person", date = "2026-12-13", target = id, text = "x" },
            s => new NoteModel(s), p => p.OnPostAsync()));
        var freeText = await AllAsync(id => PostAsync(TeamViewer, new { scope = "overview:1", kind = "person", date = "2026-12-13", target = id, text = "x", baseVersion = 0 },
            s => new FreeTextModel(s), p => p.OnPostAsync()));
        var restore = await AllAsync(id => PostAsync(TeamViewer, new { scope = "overview:1", kind = "person", date = "2026-12-13", target = id, version = 1, baseVersion = 1 },
            s => new FreeTextRestoreModel(s), p => p.OnPostAsync()));

        foreach (var probes in new[] { note, freeText, restore })
        {
            probes.Should().OnlyContain(p => p.Status == 403);
            probes.Distinct().Should().ContainSingle("the target is not even looked at on a read-only level");
        }
        (await _h.NoteCountAsync()).Should().Be(notesBefore);
        (await _h.FreeTextCountAsync()).Should().Be(textsBefore);
        await _h.ShouldHaveNoSideEffectsAsync();
    }

    // ---- AssignmentDetails: an Overview scope has no chip details at all, for anyone ---------------------------------------------------

    [Theory]
    [InlineData("shift", W.Alice)]
    [InlineData("shift", W.Ina)]
    [InlineData("chore", W.Ina)]
    [InlineData("duty", W.Rina)]
    [InlineData("shift", Nobody)]
    public async Task AssignmentDetails_OnAnOverviewScope_IsTheSame404_ForAListedPerson_AHiddenOne_AndNobody(string type, int person)
    {
        async Task<Probe> AskAsync(int viewer, string t, int user)
        {
            using var caller = World.As(viewer);
            var names = new Mock<ICompanyLocalizationService>();
            names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
                .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
            var localizer = new Mock<IStringLocalizer<SharedResources>>();
            localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
            var feature = new Mock<IAnnotationFeature>();
            feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(true);
            var model = new AssignmentDetailsModel(feature.Object, W.Resolver(caller), W.Authorizer(caller),
                new AssignmentDetailsService(caller.Db, W.Validator(caller.Db), caller.Tenant, names.Object, localizer.Object),
                NullLogger<AssignmentDetailsModel>.Instance)
            {
                PageContext = new PageContext { HttpContext = caller.Http }
            };
            var result = await model.OnGetAsync(t, "overview:1", null, user.ToString(CultureInfo.InvariantCulture), "2026-12-13");
            return Describe(result, caller.Http.Response.Headers);
        }

        foreach (var viewer in new[] { TeamViewer, DeskMember })
        {
            var probe = await AskAsync(viewer, type, person);
            probe.Status.Should().Be(404, "the Overview and Team chips have no details yet (OV-01 / TM-01)");
            probe.Should().Be(await AskAsync(viewer, type, Nobody));
        }
    }
}
