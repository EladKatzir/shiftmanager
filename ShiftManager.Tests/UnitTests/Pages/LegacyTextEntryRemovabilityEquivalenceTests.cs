using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Pages.Api.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Pages.Annotations;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// LEG-03 (D13, D40; AC 20): the × of a person note and the Delete of its details must be offered EXACTLY when
/// <c>DeleteTextEntry</c> would allow it — "no × that 403s, no hidden × the server would allow". The rule lives in
/// <see cref="LegacyTextEntryRemovability"/>; this class proves it against the REAL <see cref="DeleteTextEntryModel"/>, for
/// every FND-04 persona (the real role-template grants) over a spread of rows — a colleague of the desk, another desk of
/// the molecule, another molecule, the Tech molecule, another Project, a DEACTIVATED user's row, the persona's own row, a note
/// the persona wrote, and a row of a user who no longer exists — with the viewer on their home desk and, for the
/// multi-desk personas, SWITCHED to a member desk (LEG-01 review Minor 3: nothing here may depend on the home-desk claim).
/// </summary>
public sealed class LegacyTextEntryRemovabilityEquivalenceTests : IAsyncLifetime
{
    private AnnotationEndpointHarness _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await AnnotationEndpointHarness.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly DateOnly D = W.D;

    /// <summary>Every persona at home, plus the multi-desk ones switched to a member desk.</summary>
    public static TheoryData<int, int?> Viewers
    {
        get
        {
            var data = new TheoryData<int, int?>();
            foreach (var persona in new[]
                     {
                         W.PEmployee, W.PLead, W.PBRDirector, W.PMoleculeAdmin, W.PAssigner, W.PTrainee, W.PGroupUser, W.PMil,
                         W.PTemplateless, W.POnDutyManager, W.POwner, W.POtherMoleculeAdmin, W.POtherDeskDirector, W.PP2Manager,
                         W.PSiblingAssigner, W.PTechAdmin, W.PTechEmployee, W.Owner, W.Employee, W.Lead
                     })
                data.Add(persona, null);
            data.Add(W.PMil, W.Desk3);        // member of Desk3 (Molecule 2)
            data.Add(W.PGroupUser, W.Desk2);  // member of Desk2
            data.Add(W.MultiDesk, W.Desk7);   // member of Desk7
            data.Add(W.Owner, W.Desk4);       // the Owner selector, Project 2's desk
            return data;
        }
    }

    // ---- the rows -------------------------------------------------------------------------------------------------------

    private sealed record Seeded(string Label, int EntryId, int RowUser, int Author);

    private List<Seeded> SeedFor(int viewer)
    {
        var rows = new List<(string Label, int RowUser, int Author, int? Company)>
        {
            ("a colleague of the desk, written by a colleague", W.Alice, W.Carol, null),
            ("another desk of the molecule", W.Bob, W.Carol, null),
            ("another molecule", W.Dan, W.Carol, null),
            ("a deactivated user's row", W.Ina, W.Carol, null),
            ("the Tech molecule", W.Tom, W.Carol, null),
            ("another Project", W.Pat, W.Carol, null),
            ("the viewer's own row", viewer, W.Carol, null),
            ("a note the viewer wrote", W.Alice, viewer, null),
            ("a user who no longer exists", 9999, W.Carol, W.Desk1)
        };
        var seeded = new List<Seeded>();
        foreach (var (label, rowUser, author, company) in rows)
        {
            var entry = new CalendarTextEntry
            {
                UserId = rowUser, Date = D, Text = label, CompanyId = company ?? W.HomeDeskOf(rowUser), CreatedByUserId = author,
                CreatedAt = DateTime.UtcNow, EntryType = CalendarTextEntryType.QuickEntry
            };
            World.Db.CalendarTextEntries.Add(entry);
            World.Db.SaveChanges();
            seeded.Add(new Seeded(label, entry.Id, rowUser, author));
        }
        World.Db.ChangeTracker.Clear();
        return seeded;
    }

    private async Task<int> DeleteStatusAsync(int viewer, int? switchedDesk, int entryId)
    {
        using var caller = World.As(viewer, switchedDesk);
        caller.Http.Request.Method = "POST";
        caller.Http.Request.ContentType = "application/json";
        caller.Http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id = entryId })));
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var page = new DeleteTextEntryModel(new CalendarTextEntryService(caller.Db), Mock.Of<IAuditLogService>(), caller.Grants,
            Mock.Of<ICalendarNotificationService>(), caller.Db, NullLogger<DeleteTextEntryModel>.Instance, localizer.Object)
        {
            PageContext = new PageContext { HttpContext = caller.Http }
        };
        return AnnotationEndpointHarness.StatusOf(await page.OnPostAsync());
    }

    // ---- the helper == the endpoint's rule -----------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Viewers))]
    public async Task TheHelper_IsWhatDeleteTextEntryWouldAnswer_ForEveryPersona(int viewer, int? switchedDesk)
    {
        var seeded = SeedFor(viewer);
        bool[] withAuthors, withLookup;
        using (var caller = World.As(viewer, switchedDesk))
        {
            var companies = await LegacyTextEntryRemovability.LoadRowCompaniesAsync(caller.Db, seeded.Select(s => s.RowUser));
            // (a) the endpoint's way: the author comes with the row
            withAuthors = (await LegacyTextEntryRemovability.ComputeAsync(caller.Grants, new CalendarTextEntryService(caller.Db), viewer,
                seeded.Select(s => new LegacyTextEntryFact(s.EntryId, s.RowUser, s.Author)).ToList(), companies)).ToArray();
            // (b) the grids' way: only the ids, the authors are looked up
            withLookup = (await LegacyTextEntryRemovability.ComputeAsync(caller.Grants, new CalendarTextEntryService(caller.Db), viewer,
                seeded.Select(s => new LegacyTextEntryFact(s.EntryId, s.RowUser)).ToList(), companies)).ToArray();
        }

        withLookup.Should().Equal(withAuthors, "the author is the same whether the row brings it or the service looks it up");
        for (var i = 0; i < seeded.Count; i++)
        {
            var status = await DeleteStatusAsync(viewer, switchedDesk, seeded[i].EntryId);   // removes the note when allowed: read first (above)
            withAuthors[i].Should().Be(status == 200,
                $"{seeded[i].Label}: the offered × must equal DeleteTextEntry's verdict (it answered {status})");
        }
    }

    [Fact]
    public async Task TheMatrix_IsNotVacuous_SomePersonasMayAndSomeMayNot()
    {
        // the anchors the equivalence above is judged by: a plain employee owns only their own row and their own notes,
        // a Lead (AssignShifts for the molecule) removes any note on its desks' people, even a deactivated one's
        var employee = SeedFor(W.PEmployee);
        using (var caller = World.As(W.PEmployee))
        {
            var companies = await LegacyTextEntryRemovability.LoadRowCompaniesAsync(caller.Db, employee.Select(s => s.RowUser));
            var verdicts = await LegacyTextEntryRemovability.ComputeAsync(caller.Grants, new CalendarTextEntryService(caller.Db),
                W.PEmployee, employee.Select(s => new LegacyTextEntryFact(s.EntryId, s.RowUser, s.Author)).ToList(), companies);
            employee.Where((_, i) => verdicts[i]).Select(s => s.Label)
                .Should().BeEquivalentTo("the viewer's own row", "a note the viewer wrote");
        }

        var lead = SeedFor(W.PLead);
        using (var caller = World.As(W.PLead))
        {
            var companies = await LegacyTextEntryRemovability.LoadRowCompaniesAsync(caller.Db, lead.Select(s => s.RowUser));
            var verdicts = await LegacyTextEntryRemovability.ComputeAsync(caller.Grants, new CalendarTextEntryService(caller.Db),
                W.PLead, lead.Select(s => new LegacyTextEntryFact(s.EntryId, s.RowUser, s.Author)).ToList(), companies);
            var allowed = lead.Where((_, i) => verdicts[i]).Select(s => s.Label).ToList();
            allowed.Should().Contain(new[]
            {
                "a colleague of the desk, written by a colleague", "a deactivated user's row", "the viewer's own row", "a note the viewer wrote"
            });
            allowed.Should().NotContain(new[] { "another molecule", "another Project", "a user who no longer exists" });
        }
    }

    // ---- the endpoint's offered Delete == the same rule ---------------------------------------------------------------------------

    private async Task<IActionResult> GetBAsync(int viewer, int? switchedDesk, int id, string scope) =>
        await _h.GetAsync(viewer, "?type=B&id=" + id + "&scope=" + Uri.EscapeDataString(scope), LegacyNoteTypeBEndpointTests.Make,
            m => m.OnGetAsync(), switchedDesk);

    [Theory]
    [MemberData(nameof(Viewers))]
    public async Task TheDeleteTheDetailsOffer_IsWhatDeleteTextEntryWouldAnswer_ForEveryPersona(int viewer, int? switchedDesk)
    {
        // Desk1's people on Desk1's Overview (a deactivated user and the viewer's own row included), and Alice on the Shifts
        // By Person calendar of Molecule 1. A fresh set of notes per scope: a note the first probe removes is gone for the next.
        foreach (var scope in new[] { "overview:1", "shifts:1:1" })
        {
            var seeded = SeedFor(viewer);
            var probes = scope == "overview:1"
                ? seeded.Where(s => s.RowUser is W.Alice or W.Ina || (s.RowUser == viewer && W.HomeDeskOf(viewer) == W.Desk1))
                : seeded.Where(s => s.RowUser == W.Alice);

            foreach (var entry in probes)
            {
                var detail = await GetBAsync(viewer, switchedDesk, entry.EntryId, scope);
                var status = AnnotationEndpointHarness.StatusOf(detail);
                if (status == 404)
                    continue;   // the viewer cannot open that calendar at all (the resolver): nothing is offered, nothing to compare

                status.Should().Be(200, $"{entry.Label} on {scope}");
                var offered = AnnotationEndpointHarness.JsonOf(detail).GetProperty("actions").GetProperty("canDelete").GetBoolean();
                var deleteStatus = await DeleteStatusAsync(viewer, switchedDesk, entry.EntryId);
                offered.Should().Be(deleteStatus == 200,
                    $"{entry.Label} on {scope}: the offered Delete must equal DeleteTextEntry's verdict (it answered {deleteStatus})");
                // a removed note is gone: the same read now answers 404, never a stale 200
                if (deleteStatus == 200)
                    AnnotationEndpointHarness.StatusOf(await GetBAsync(viewer, switchedDesk, entry.EntryId, scope)).Should().Be(404);
            }
        }
    }
}
