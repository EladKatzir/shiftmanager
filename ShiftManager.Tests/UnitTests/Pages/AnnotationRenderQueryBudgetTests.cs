using System.Globalization;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// ANN-PERF (R162, FF_CALENDAR_ANNOTATIONS on): a calendar page render resolved the calendar and evaluated the viewer's
/// annotation permissions TWICE - once for the page's mode configuration (<see cref="CalendarModeConfigBuilder"/>) and again in
/// the grid component (<see cref="CalendarAnnotationGridBuilder"/>), 15-27 SQL commands each. Measured with this class before
/// the fix (grid component alone): On-Call 27 commands (Employee) / 19 (MoleculeAdmin), Chores 17-19; in the perf data the
/// switch added +38 (On-Call) and +36 (Chores) commands per request. Both builders now share the request's
/// <see cref="CalendarRenderAccessCache"/>.
/// <list type="bullet">
/// <item>the grid component sends exactly the two range reads (<c>CalendarFreeTexts</c>, <c>CalendarCellNotes</c>) once the mode
/// configuration has run: no second resolution, no second permission evaluation;</item>
/// <item>the switch-on extra of a render (ON commands minus OFF commands, same request) is the same whatever the number of
/// desks, people, duties, annotations and days on the page;</item>
/// <item>the switch-off render sends no command to the annotation, preference or draft tables (untouched).</item>
/// </list>
/// The rendered HTML with and without the cache is compared byte for byte in <see cref="AnnotationRenderCacheParityTests"/>.
/// Real SQLite (<see cref="CalendarAnnotationWorld"/>, <see cref="OnCallPageKit"/>, <see cref="ChoresPageKit"/>).
/// </summary>
public sealed class AnnotationRenderQueryBudgetTests : IDisposable
{
    private const int FirstExtraDesk = 2000;
    private const int FirstExtraPerson = 3000;
    private static readonly string[] AnnotationAndDraftTables =
    {
        "CalendarFreeTexts", "CalendarCellNotes", "CalendarFreeTextRevisions", "CalendarCellNoteRevisions",
        "UserCalendarModePreferences", "DraftAnnotationChanges", "DraftSessions"
    };

    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        var service = new CalendarAnnotationService(_world.Db, new W.FixedTime(W.D));
        var onDuty = CalendarRef.OnDuty(W.Area1);
        await service.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, W.D, 0), "Backup", 0, W.POnDutyManager);
        await service.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DateHeader, W.D, 0), "Holiday", 0, W.POnDutyManager);
        await service.CreateNoteAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, W.D, 1), "call first", W.PEmployee);
        var chores = CalendarRef.Chores(W.Molecule1);
        await service.SaveFreeTextAsync(new CellAnchor(chores, AnnotationAnchorKind.DateHeader, W.D, 0), "Inspection", 0, W.POwner);
        await service.CreateNoteAsync(new CellAnchor(chores, AnnotationAnchorKind.PersonDay, W.D, W.PEmployee), "swap?", W.PEmployee);
        _world.Db.ChangeTracker.Clear();
    }

    /// <summary>More of everything a page draws: desks of Area 1 with people, people on Desk 1 (Chores rows), duties and
    /// annotations on every day of the month.</summary>
    private async Task GrowAsync()
    {
        for (var i = 0; i < 10; i++)
        {
            var id = FirstExtraDesk + i;
            _world.Db.Companies.Add(new Company
            {
                Id = id,
                Name = string.Create(CultureInfo.InvariantCulture, $"G{id}"),
                Slug = string.Create(CultureInfo.InvariantCulture, $"g{id}"),
                DisplayName = string.Create(CultureInfo.InvariantCulture, $"G{id}"),
                MoleculeId = i % 2 == 0 ? W.Molecule1 : W.Molecule2
            });
        }
        for (var i = 0; i < 30; i++)
        {
            var id = FirstExtraPerson + i;
            _world.Db.Users.Add(new AppUser
            {
                Id = id,
                CompanyId = i < 20 ? W.Desk1 : FirstExtraDesk + (i % 10),
                Email = string.Create(CultureInfo.InvariantCulture, $"p{id}@annperf.test"),
                DisplayName = string.Create(CultureInfo.InvariantCulture, $"P {id}"),
                IsActive = true,
                DoesShifts = true,
                DoesChores = true,
                JobTypeId = W.Alhut,
                Rank = MilitaryRank.Seren
            });
        }
        await _world.Db.SaveChangesAsync();

        var service = new CalendarAnnotationService(_world.Db, new W.FixedTime(W.D));
        var onDuty = CalendarRef.OnDuty(W.Area1);
        var chores = CalendarRef.Chores(W.Molecule1);
        var first = new DateOnly(W.D.Year, W.D.Month, 1);
        for (var day = first; day.Month == W.D.Month; day = day.AddDays(1))
        {
            var person = FirstExtraPerson + day.Day % 20;
            _world.Db.OnDuties.Add(new OnDuty { UserId = person, Type = OnDutyType.Hakam, Date = day, CreatedBy = W.Owner });
            if (day == W.D)
                continue; // the base seed already annotated W.D
            await service.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, day, 0), "d", 0, W.POnDutyManager);
            await service.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DateHeader, day, 0), "h", 0, W.POnDutyManager);
            await service.CreateNoteAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, day, 1), "n", W.PEmployee);
            await service.SaveFreeTextAsync(new CellAnchor(chores, AnnotationAnchorKind.DateHeader, day, 0), "c", 0, W.POwner);
            await service.CreateNoteAsync(new CellAnchor(chores, AnnotationAnchorKind.PersonDay, day, person), "p", W.PEmployee);
        }
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    // ---- On-Call ------------------------------------------------------------------------------------------------------

    private async Task<(int Total, int Grid, AnnotationQueryCounter Counter)> OnCallRenderAsync(int persona, bool switchOn,
        string viewMode = "week")
    {
        var counter = new AnnotationQueryCounter();
        using var page = new OnCallPageKit(_world, persona, switchOn: switchOn, interceptor: counter);
        var model = page.Model(W.Area1, viewMode: viewMode);
        await model.OnGetAsync();
        var config = await page.ModeConfigAsync(model);
        if (config is not null)
            model.CalendarData.AnnotationConfig = config;
        var beforeGrid = counter.Commands.Count;
        await page.InvokeGridAsync(model.CalendarData);
        return (counter.Commands.Count, counter.Commands.Count - beforeGrid, counter);
    }

    [Theory]
    [InlineData(W.PEmployee)]
    [InlineData(W.PMoleculeAdmin)]
    [InlineData(W.POnDutyManager)]
    [InlineData(W.PAssigner)]
    [InlineData(W.PTrainee)]
    [InlineData(W.POwner)]
    public async Task OnCall_TheGridComponent_SendsOnlyTheTwoRangeReads_AfterTheModeConfiguration(int persona)
    {
        await SeedAsync();

        var (_, grid, counter) = await OnCallRenderAsync(persona, switchOn: true);

        grid.Should().Be(2, "the grid reuses the mode configuration's resolution and permissions (ANN-PERF): only the range reads");
        counter.CountFor("CalendarFreeTexts").Should().Be(1);
        counter.CountFor("CalendarCellNotes").Should().Be(1);
        counter.CountFor("UserCalendarModePreferences").Should().Be(1);
    }

    [Theory]
    [InlineData(W.PEmployee)]
    [InlineData(W.PMoleculeAdmin)]
    [InlineData(W.POnDutyManager)]
    [InlineData(W.POwner)]
    public async Task OnCall_TheSwitchOnExtra_IsTheSame_WhateverTheRowsPeopleAnnotationsAndDays(int persona)
    {
        await SeedAsync();
        var smallOn = (await OnCallRenderAsync(persona, true)).Total;
        var smallOff = (await OnCallRenderAsync(persona, false)).Total;

        await GrowAsync();
        var weekOn = (await OnCallRenderAsync(persona, true)).Total;
        var weekOff = (await OnCallRenderAsync(persona, false)).Total;
        var monthOn = (await OnCallRenderAsync(persona, true, "month")).Total;
        var monthOff = (await OnCallRenderAsync(persona, false, "month")).Total;

        (weekOn - weekOff).Should().Be(smallOn - smallOff, "the annotation read path is a constant number of queries per request");
        (monthOn - monthOff).Should().Be(smallOn - smallOff, "a month view costs the annotation path no more than a week");
    }

    [Fact]
    public async Task OnCall_SwitchOff_SendsNothingToTheAnnotationOrDraftTables()
    {
        await SeedAsync();

        var (_, _, counter) = await OnCallRenderAsync(W.PEmployee, switchOn: false);

        foreach (var table in AnnotationAndDraftTables)
            counter.CountFor(table).Should().Be(0, table);
    }

    // ---- Chores -------------------------------------------------------------------------------------------------------

    private async Task<(int Total, int Grid, AnnotationQueryCounter Counter)> ChoresRenderAsync(int persona, bool switchOn,
        string viewMode = "week")
    {
        var counter = new AnnotationQueryCounter();
        using var page = new ChoresPageKit(_world, persona, switchOn: switchOn, interceptor: counter);
        var model = page.Model(W.Molecule1, W.D, viewMode);
        await model.OnGetAsync();
        var config = await page.ModeConfigAsync(model);
        if (config is not null)
            model.CalendarData.AnnotationConfig = config;
        model.CalendarData.Rows.Should().NotBeEmpty("the Chores grid of Molecule 1 has people");
        var beforeGrid = counter.Commands.Count;
        await page.InvokeGridAsync(model.CalendarData);
        return (counter.Commands.Count, counter.Commands.Count - beforeGrid, counter);
    }

    [Theory]
    [InlineData(W.PEmployee)]
    [InlineData(W.PMoleculeAdmin)]
    [InlineData(W.PLead)]
    [InlineData(W.PTrainee)]
    [InlineData(W.POwner)]
    public async Task Chores_TheGridComponent_SendsOnlyTheTwoRangeReads_AfterTheModeConfiguration(int persona)
    {
        await SeedAsync();

        var (_, grid, counter) = await ChoresRenderAsync(persona, switchOn: true);

        grid.Should().Be(2, "the grid reuses the mode configuration's resolution and permissions (ANN-PERF): only the range reads");
        counter.CountFor("CalendarFreeTexts").Should().Be(1);
        counter.CountFor("CalendarCellNotes").Should().Be(1);
        counter.CountFor("UserCalendarModePreferences").Should().Be(1);
    }

    [Theory]
    [InlineData(W.PEmployee)]
    [InlineData(W.PMoleculeAdmin)]
    [InlineData(W.POwner)]
    public async Task Chores_TheSwitchOnExtra_IsTheSame_WhateverTheRowsPeopleAnnotationsAndDays(int persona)
    {
        await SeedAsync();
        var smallOn = (await ChoresRenderAsync(persona, true)).Total;
        var smallOff = (await ChoresRenderAsync(persona, false)).Total;

        await GrowAsync();
        var weekOn = (await ChoresRenderAsync(persona, true)).Total;
        var weekOff = (await ChoresRenderAsync(persona, false)).Total;
        var monthOn = (await ChoresRenderAsync(persona, true, "month")).Total;
        var monthOff = (await ChoresRenderAsync(persona, false, "month")).Total;

        (weekOn - weekOff).Should().Be(smallOn - smallOff, "the annotation read path is a constant number of queries per request");
        (monthOn - monthOff).Should().Be(smallOn - smallOff, "a month view costs the annotation path no more than a week");
    }

    [Fact]
    public async Task Chores_SwitchOff_SendsNothingToTheAnnotationOrDraftTables()
    {
        await SeedAsync();

        var (_, _, counter) = await ChoresRenderAsync(W.PEmployee, switchOn: false);

        foreach (var table in AnnotationAndDraftTables)
            counter.CountFor(table).Should().Be(0, table);
    }

    // ---- the cache itself ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheCache_AnswersWhatTheResolverAndTheAuthorizerAnswer_AndAsksThemOncePerCalendarAndViewer()
    {
        await SeedAsync();
        var counter = new AnnotationQueryCounter();
        using var page = new OnCallPageKit(_world, W.PMoleculeAdmin, interceptor: counter);
        var cache = page.Access!;
        var scope = CalendarRef.OnDuty(W.Area1).ScopeKey;

        var context = await cache.ResolveAsync(scope, W.PMoleculeAdmin);
        var permissions = await cache.GetPermissionsAsync(context, W.PMoleculeAdmin);
        var once = counter.Commands.Count;
        (await cache.ResolveAsync(scope, W.PMoleculeAdmin)).Should().BeSameAs(context);
        (await cache.GetPermissionsAsync(context, W.PMoleculeAdmin)).Should().BeSameAs(permissions);
        counter.Commands.Count.Should().Be(once, "the second asker is answered from memory");

        // Another calendar, same viewer: asked again (never matched across scope keys).
        var other = await cache.ResolveAsync(CalendarRef.Chores(W.Molecule1).ScopeKey, W.PMoleculeAdmin);
        other.Should().NotBeSameAs(context);
        counter.Commands.Count.Should().BeGreaterThan(once);

        // Same calendar, another viewer (review M2): asked again for the resolution AND for the permissions - a cache keyed by
        // the scope (or the context) alone would hand the MoleculeAdmin's answers to the Employee.
        var beforeOtherViewer = counter.Commands.Count;
        var employeeContext = await cache.ResolveAsync(scope, W.PEmployee);
        employeeContext.Should().NotBeSameAs(context);
        counter.Commands.Count.Should().BeGreaterThan(beforeOtherViewer, "another viewer's resolution is computed, not reused");

        var beforeOtherPermissions = counter.Commands.Count;
        var employeeOnAdminsContext = await cache.GetPermissionsAsync(context, W.PEmployee);
        employeeOnAdminsContext.Should().NotBeSameAs(permissions);
        employeeOnAdminsContext.UserId.Should().Be(W.PEmployee);
        counter.Commands.Count.Should().BeGreaterThan(beforeOtherPermissions, "another viewer's permissions are computed, not reused");
        (await cache.GetPermissionsAsync(context, W.PMoleculeAdmin)).Should().BeSameAs(permissions,
            "the first viewer's entry is untouched");
    }
    // ---- one permission evaluation --------------------------------------------------------------------------------------

    // EF writes its SQL over several lines: the shapes are matched with whitespace-insensitive patterns.
    private static bool IsAllRowsGrantRead(string sql) =>
        System.Text.RegularExpressions.Regex.IsMatch(sql,
            "FROM\\s+\"Grants\"\\s+AS\\s+\"g\"\\s+INNER\\s+JOIN\\s+\"GrantTypes\"[\\s\\S]*WHERE\\s+\"g\"\\.\"UserId\"\\s*=\\s*@\\w+\\s*$")
        && !IsPerKeyGrantRead(sql);

    private static bool IsPerKeyGrantRead(string sql) =>
        System.Text.RegularExpressions.Regex.IsMatch(sql,
            "FROM\\s+\"Grants\"\\s+AS\\s+\"g\"\\s+INNER\\s+JOIN\\s+\"GrantTypes\"[\\s\\S]*\"g\"\\.\"GrantTypeId\"\\s*=\\s*@__grantTypeId");

    public static TheoryData<int, string> EvaluationCases()
    {
        // Shifts is left out: its evaluation also consumes IShiftAssignScope, which reads grant rows per key on its own (always-on
        // code this task does not touch); the golden test (AnnotationPermissionsGoldenTests) pins its answers.
        var data = new TheoryData<int, string>();
        var scopes = new[]
        {
            CalendarRef.OnDuty(W.Area1).ScopeKey, CalendarRef.Chores(W.Molecule1).ScopeKey,
            CalendarRef.Overview(W.Desk1).ScopeKey, CalendarRef.Overview(W.Desk2).ScopeKey
        };
        foreach (var persona in new[] { W.PEmployee, W.PLead, W.PMoleculeAdmin, W.POnDutyManager, W.PAssigner, W.PTrainee, W.POwner })
            foreach (var scope in scopes)
                data.Add(persona, scope);
        return data;
    }

    [Theory]
    [MemberData(nameof(EvaluationCases))]
    public async Task OnePermissionEvaluation_ReadsTheCallersGrantRowsAtMostOnce_NeverPerGrantKey(int persona, string scopeKey)
    {
        await SeedAsync();
        // On-Duty consumes OnDutyService.CanEditOnCallAreaAsync (P0-07), which reads grant rows per on-call key on its own:
        // those reads are its, not the authorizer's, so they are measured alone and allowed.
        var consumed = 0;
        if (scopeKey.StartsWith("onduty:", StringComparison.Ordinal))
        {
            var alone = new AnnotationQueryCounter();
            using var probe = new OnCallPageKit(_world, persona, interceptor: alone);
            var onDuty = new ShiftManager.Services.OnDutyService(probe.Db,
                new ChoresPageHarness.FixedAccessor { HttpContext = probe.Http }, Moq.Mock.Of<ShiftManager.Services.IDirectorService>(),
                probe.Grants, Microsoft.Extensions.Logging.Abstractions.NullLogger<ShiftManager.Services.OnDutyService>.Instance,
                Moq.Mock.Of<ShiftManager.Services.IFeatureFlagService>(), Moq.Mock.Of<ShiftManager.Services.IBusyService>());
            await onDuty.CanEditOnCallAreaAsync(persona, W.Area1);
            consumed = alone.Commands.Count(IsPerKeyGrantRead);
        }

        var counter = new AnnotationQueryCounter();
        using var page = new OnCallPageKit(_world, persona, interceptor: counter);
        var context = await page.Access!.ResolveAsync(scopeKey, persona);
        counter.Reset();

        await page.Access.GetPermissionsAsync(context, persona);

        counter.Commands.Count(IsAllRowsGrantRead).Should().Be(context.CanView ? 1 : 0,
            "the authorizer reads the caller's grant rows once per evaluation (ANN-PERF); a level the caller cannot view reads none");
        counter.Commands.Count(IsPerKeyGrantRead).Should().Be(consumed,
            "no grant-row read per grant key is left in the authorizer (only the consumed On-Duty check's own reads)");
    }
}
