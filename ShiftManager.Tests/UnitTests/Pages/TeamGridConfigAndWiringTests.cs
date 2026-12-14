using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// TM-01: the two small contracts the Team page depends on.
/// <list type="bullet">
/// <item><see cref="AnnotationConfig.ForTeamGrid"/>: the grid of the Team page gets a COPY of the page's mode configuration whose
/// scope is the Overview of the viewed desk (the projection) and whose calendar key stays <c>team:{desk}</c> (so the grid is
/// <see cref="AnnotationConfig.IsTeam"/>, read-only); it never carries a draft session; no Team key or no desk gives no grid
/// configuration at all (today's page).</item>
/// <item>the grid builder treats an <see cref="AnnotationConfig.IsTeam"/> config as read-only for EVERY viewer (also the desk's own
/// writer) and never draws a staged overlay on it, whatever <see cref="AnnotationConfig.DraftSessionId"/> says.</item>
/// <item>source pins of <c>Pages/Calendar/Team.cshtml</c> (the page's behaviour is in <c>tests/js/team-refresh.test.js</c> and the
/// page tests): the grid configuration is handed over only when the mode configuration exists (the switch); the refresh script is
/// one block inside that gate; the zero-row branch draws the grid (the header projection) before the empty state, as a statement
/// that adds no byte when the switch is off.</item>
/// </list>
/// </summary>
public sealed class TeamGridConfigAndWiringTests
{
    private static AnnotationConfig ModeConfig(int desk = 1) => new()
    {
        ScopeKey = $"team:{desk}",
        CalendarKey = $"team:{desk}",
        UserId = 62,
        Mode = CalendarInteractionMode.QuickEntry,
        FreeTextModeAvailable = false,
        QuickEntryAvailable = true,
        CanAssign = false,
        LegacyChoreNoteMode = false,
        DraftSessionId = 77,
        Enabled = true
    };

    // ---- ForTeamGrid -----------------------------------------------------------------------------------------------------

    [Fact]
    public void ForTeamGrid_IsTheOverviewScopeOfTheViewedDesk_UnderTheTeamCalendarKey()
    {
        var grid = AnnotationConfig.ForTeamGrid(ModeConfig(desk: 7), 7);

        grid.Should().NotBeNull();
        grid!.ScopeKey.Should().Be("overview:7");
        grid.CalendarKey.Should().Be("team:7");
        grid.IsTeam.Should().BeTrue("the key stays a Team key: that is what makes the grid read-only");
        grid.TabId.Should().BeNull();
    }

    [Fact]
    public void ForTeamGrid_CopiesTheModeFields_ButNeverTheDraftSession_AndNeverMutatesThePageConfig()
    {
        var page = ModeConfig(desk: 3);

        var grid = AnnotationConfig.ForTeamGrid(page, 3)!;

        grid.Should().NotBeSameAs(page);
        grid.UserId.Should().Be(62);
        grid.Mode.Should().Be(CalendarInteractionMode.QuickEntry);
        grid.QuickEntryAvailable.Should().BeTrue();
        grid.FreeTextModeAvailable.Should().BeFalse();
        grid.CanAssign.Should().BeFalse();
        grid.DraftSessionId.Should().BeNull("a Team grid never carries a draft session: nothing is staged on Team");
        page.ScopeKey.Should().Be("team:3", "the selector and the assets keep the page configuration untouched");
        page.CalendarKey.Should().Be("team:3");
        page.DraftSessionId.Should().Be(77);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-4)]
    public void ForTeamGrid_WithoutAValidDesk_IsNull(int? desk)
    {
        AnnotationConfig.ForTeamGrid(ModeConfig(), desk).Should().BeNull();
    }

    [Fact]
    public void ForTeamGrid_WithoutTheModeConfigurationOfTheSwitchOffPage_IsNull()
    {
        AnnotationConfig.ForTeamGrid(null, 1).Should().BeNull("the switch is off: the page builds no configuration and the grid gets none");
    }

    [Theory]
    [InlineData("overview:1")]
    [InlineData("shifts:1:2")]
    [InlineData("chores:1")]
    [InlineData("")]
    public void ForTeamGrid_OfAConfigThatIsNotTheTeamPages_IsNull(string calendarKey)
    {
        var notTeam = new AnnotationConfig { ScopeKey = calendarKey, CalendarKey = calendarKey };

        AnnotationConfig.ForTeamGrid(notTeam, 1).Should().BeNull("only the Team page's own configuration is turned into a Team grid");
    }

    [Fact]
    public void ForTeamGrid_OfAnotherDesksTeamKey_IsNull_TheKeyAndTheDeskMustAgree()
    {
        AnnotationConfig.ForTeamGrid(ModeConfig(desk: 2), 1).Should().BeNull();
    }

    // ---- the grid builder over a Team config -----------------------------------------------------------------------------------

    [Fact]
    public async Task ATeamConfig_IsReadOnlyForTheDesksOwnWriter_AndDrawsNoStagedOverlay_WhateverTheDraftSessionSays()
    {
        using var kit = await DraftAnnotationTestKit.CreateAsync();
        var h = kit.H;
        var desk1 = CalendarRef.Overview(W.Desk1);
        var session = await kit.AddSessionAsync(W.PEmployee);
        h.World.Db.DraftAnnotationChanges.Add(new DraftAnnotationChange
        {
            DraftSessionId = session,
            Op = DraftAnnotationOp.FreeTextSet,
            ScopeKey = desk1.ScopeKey,
            CalendarKey = desk1.CalendarKey,
            CalendarKind = AnnotationCalendarKind.Overview,
            DeskCompanyId = W.Desk1,
            AnchorKind = AnnotationAnchorKind.PersonDay,
            Date = W.D,
            TargetId = W.Alice,
            SubjectUserId = W.Alice,
            Text = "STAGED-ONLY",
            BaseVersion = 0,
            UpdatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc)
        });
        await h.World.Db.SaveChangesAsync();
        h.World.Db.ChangeTracker.Clear();

        async Task<CalendarAnnotationGrid?> Build(string calendarKey)
        {
            using var caller = h.World.As(W.PEmployee);
            var time = new W.FixedTime(W.D);
            var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
                new CalendarAnnotationService(caller.Db, time), time, kit.Staging(caller),
                new TeamProjectionRoster(caller.Db, W.JobTypes(caller.Db)), caller.Db);
            var config = new AnnotationConfig { ScopeKey = desk1.ScopeKey, CalendarKey = calendarKey, DraftSessionId = session };
            return await builder.BuildAsync(config, W.PEmployee, W.D, W.D.AddDays(6), new[] { $"user-{W.Alice}" });
        }

        var overview = await Build("overview:1");
        var team = await Build("team:1");

        overview!.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Alice)?.Staged?.Text.Should().Be("STAGED-ONLY",
            "control: the desk's own writable Overview grid draws the staged overlay of the viewer's active session");
        team.Should().NotBeNull();
        team!.Cell(AnnotationAnchorKind.PersonDay, W.D, W.Alice)?.Staged.Should().BeNull("a Team grid draws no staged overlay");
        team.Rows.Values.Should().OnlyContain(r => !r.Writable);
        team.HeaderWritable.Should().BeFalse();
        team.HasWritableRow.Should().BeFalse();
    }

    // ---- source pins of Team.cshtml --------------------------------------------------------------------------------------------

    private static string PageSource()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Pages", "Calendar", "Team.cshtml")))
            dir = Path.GetDirectoryName(dir);
        dir.Should().NotBeNull("the repository root is above the test binaries");
        return File.ReadAllText(Path.Combine(dir!, "Pages", "Calendar", "Team.cshtml")).Replace("\r\n", "\n");
    }

    [Fact]
    public void TheGridConfig_IsHandedOver_OnlyFromTheModeConfig_InTheTopCodeBlock()
    {
        var page = PageSource();

        Regex.Matches(page, @"AnnotationConfig\.ForTeamGrid\(").Count.Should().Be(1, "one hand-over");
        var at = page.IndexOf("AnnotationConfig.ForTeamGrid(", StringComparison.Ordinal);
        var modeLine = page.IndexOf("var modeConfig = await ModeConfigBuilder.ForTeamAsync(", StringComparison.Ordinal);
        modeLine.Should().BeGreaterThan(0);
        at.Should().BeGreaterThan(modeLine, "it is derived from the page's mode configuration");
        at.Should().BeLessThan(page.IndexOf("</div>", modeLine, StringComparison.Ordinal), "inside the top code block, before any markup");
        page[at..(at + 200)].Should().Contain("Model.SelectedCompanyId").And.Contain("modeConfig");
        page.Should().Contain("Model.CalendarData.AnnotationConfig", "the grid reads its config from the view model, as on Overview");
    }

    [Fact]
    public void TheRefreshScript_ExistsOnce_AndOnlyInsideTheSwitchBlock_OfTheScriptsSection()
    {
        var page = PageSource();

        Regex.Matches(page, "// TM-01").Count.Should().Be(1);
        var at = page.IndexOf("// TM-01", StringComparison.Ordinal);
        var gate = page.LastIndexOf("@if (modeConfig is not null)", at, StringComparison.Ordinal);
        gate.Should().BeGreaterThan(page.IndexOf("@section Scripts", StringComparison.Ordinal));
        // FX-2 round 3 put the realtime scripts (signalr, calendar-realtime.js, the one-line `window.CalendarTeamRealtime = { ... };` object
        // literal) between the gate and the refresh script: braces inside them balance, so what this pins is that no `}` ever closes the
        // gate's own block (the depth, counted from the gate's `{`, never goes below zero) before the script.
        var gateBlock = page[gate..at];
        var open = gateBlock.IndexOf('{');
        open.Should().BeGreaterThan(-1, "the gate opens a block");
        int depth = 0, lowest = 0;
        foreach (var c in gateBlock[(open + 1)..])
        {
            if (c == '{') depth++;
            else if (c == '}') lowest = Math.Min(lowest, --depth);
        }
        lowest.Should().Be(0, "no block closes between the switch gate and the script");
        var script = page[at..page.IndexOf("</script>", at, StringComparison.Ordinal)];
        var code = string.Join('\n', script.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        code.Should().Contain("triggerCalendarRefresh").And.Contain("visibilitychange").And.Contain("pageshow");
        code.Should().NotContain("location.reload").And.NotContain("GetOverviewData");
    }

    [Fact]
    public void TheZeroRowBranch_DrawsTheGrid_ForTheSwitchOnPage_BeforeTheEmptyState()
    {
        var page = PageSource();

        var empty = page.IndexOf("<div class=\"cal-empty\">", StringComparison.Ordinal);
        empty.Should().BeGreaterThan(0);
        var elseAt = page.LastIndexOf("else", empty, StringComparison.Ordinal);
        var branch = page[elseAt..empty];
        branch.Should().Contain("modeConfig is not null", "only the switch-on page draws the zero-row grid");
        branch.Should().Contain("ExcelCalendarTable");
        branch.Should().Contain("SelectedJobTypeId", "the header projection is shown only when a job type is selected: a grid renders");
    }

    [Fact]
    public void TheMarkupOfTheSwitchOffPage_HasNoTeamSurfaceAttribute_NoLabel_NoTeamRefreshScript_Literally()
    {
        var page = PageSource();

        page.Should().NotContain("data-calendar-surface", "the attribute is written by the grid, only with the switch on");
        page.Should().NotContain("cal-from-overview", "the label is written by the grid, only with the switch on");
    }
}
