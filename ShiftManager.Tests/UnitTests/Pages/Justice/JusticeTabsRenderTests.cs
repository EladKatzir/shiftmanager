using System.Globalization;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Pages.Shared.Justice;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Services.Justice;
using K = ShiftManager.Tests.Helpers.JusticeRenderKit;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B2, plan 10 sections 5.1 / 5.2 / 5.3: the shell (<c>_JusticeTabs.cshtml</c>) around the tables: the tab nav, the period /
/// rows / basis / compare controls, the sentences, the Chores breadcrumb, the where-to-focus list and the two layouts' form hooks.
/// Every control is a plain GET link or form, so each test also reads the link from <see cref="JusticeUrls"/> and expects the
/// very same address in the markup.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class JusticeTabsRenderTests
{
    private const string Minus = "−";

    private static readonly FairnessPeriod Week = new(FairnessPeriodKind.Week, new DateOnly(2026, 12, 13), new DateOnly(2026, 12, 19), false);

    private readonly RazorPartialRenderer _renderer;

    public JusticeTabsRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static FairnessView ShiftsView(FairnessTable? table = null, bool compare = false, FairnessBasis basis = FairnessBasis.BySize,
        FairnessRowsMode rows = FairnessRowsMode.People, int? deskId = null, FairnessPeriod? period = null, FairnessCompare? customCompare = null)
    {
        var view = K.ViewOf(FairnessTab.Shifts, table ?? K.ShiftsPeople(), compare, basis, rows, deskId, period);
        return customCompare is null ? view : view with { Query = view.Query with { Compare = customCompare } };
    }

    private Task<Rendered> Tabs(FairnessView view, bool drawer = false, string? host = null, bool basisInQuery = false, CultureInfo? culture = null,
        IReadOnlyList<FocusItem>? focus = null, bool ownAreaOnly = false)
        => K.RenderTabsAsync(_renderer, K.TabsModel(view, drawer, host, basisInQuery, focus, ownAreaOnly), culture);

    private static string[] Texts(IEnumerable<MarkupNode> nodes) => nodes.Select(n => n.InnerText()).ToArray();

    // ---- tab nav, period -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TabNav_ListsTheThreeTabs_WithAriaCurrentOnTheActiveOne_AndTheLinksFromUrls()
    {
        var view = ShiftsView();
        var page = await Tabs(view);
        var urls = K.UrlsFor(view, false);

        var nav = page.Root.Single("nav.justice-tabs__nav");
        nav.Attr("aria-label").Should().Be("Justice views");
        var links = nav.Select("a");
        Texts(links).Should().Equal("Shifts", "Chores", "On-call");
        links.Select(a => a.Attr("aria-current")).Should().Equal("page", null, null);
        links.Select(a => a.Attr("href")).Should().Equal(urls.Tab(FairnessTab.Shifts), urls.Tab(FairnessTab.Chores), urls.Tab(FairnessTab.OnCall));
        links.Should().OnlyContain(a => !a.Has("data-justice-fragment-link"), "only the drawer routes links through justice-panel.js");

        var chores = await Tabs(K.ViewOf(FairnessTab.Chores, K.ChoresPeople()));
        chores.Root.Select("nav.justice-tabs__nav a").Select(a => a.Attr("aria-current")).Should().Equal(null, "page", null);
    }

    [Fact]
    public async Task PeriodControls_OfferWeekTwoWeeksMonthAndCustom_WithTheActiveOneMarked_AndPrevNextArrows()
    {
        var view = ShiftsView();
        var page = await Tabs(view);
        var urls = K.UrlsFor(view, false);

        var kinds = page.Root.Select("div.justice-period a.justice-period__kind");
        Texts(kinds).Should().Equal("Week", "Two weeks", "Month", "Custom");
        kinds.Select(a => a.Attr("aria-current")).Should().Equal(null, null, "true", null);
        kinds.Select(a => a.Attr("href")).Should().Equal(urls.Period(FairnessPeriodKind.Week), urls.Period(FairnessPeriodKind.TwoWeeks), urls.Period(FairnessPeriodKind.Month), urls.Period(FairnessPeriodKind.Custom));
        page.Root.Single("a.justice-period__step[data-step=\"prev\"]").Attr("href").Should().Be(urls.Prev());
        page.Root.Single("a.justice-period__step[data-step=\"next\"]").Attr("href").Should().Be(urls.Next());
        page.Root.Single("a.justice-period__step[data-step=\"prev\"]").Attr("aria-label").Should().Be("Previous");
        page.Root.Single("a.justice-period__step[data-step=\"next\"]").Attr("aria-label").Should().Be("Next");
        var range = page.Root.Single(".justice-period__range");
        range.InnerText().Should().Contain("1 Dec 2026").And.Contain("31 Dec 2026");
        range.Single("span[dir=\"ltr\"]").Should().NotBeNull();

        var custom = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 9), false);
        var customPage = await Tabs(ShiftsView(period: custom));
        var form = customPage.Root.Single("form.justice-form--period");
        form.Single("input[name=\"from\"]").Attr("value").Should().Be("2026-12-03");
        form.Single("input[name=\"to\"]").Attr("value").Should().Be("2026-12-09");
        form.Single("input[name=\"from\"]").Attr("type").Should().Be("date");
        form.Single("input[name=\"period\"]").Attr("value").Should().Be("custom");
        form.Exists("button[type=\"submit\"]").Should().BeTrue("the dates wait for Apply");
        page.Root.Exists("form.justice-form--period input[type=\"date\"]").Should().BeFalse("a month shows no date inputs");
    }

    [Fact]
    public async Task CappedNote_IsShownForTheMainRange_AndForTheComparison()
    {
        var capped = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 12, 1), new DateOnly(2027, 3, 2), true);
        var cappedCompare = new FairnessCompare(FairnessCompareKind.Custom, new DateOnly(2026, 6, 1), new DateOnly(2026, 8, 31), true);

        var both = await Tabs(ShiftsView(compare: true, period: capped, customCompare: cappedCompare));
        both.Root.Single("p[data-fair-capped=\"main\"]").InnerText().Should().Be("The range was shortened to 92 days.");
        both.Root.Single("p[data-fair-capped=\"compare\"]").InnerText().Should().Be("The range was shortened to 92 days.");

        var none = await Tabs(ShiftsView());
        none.Root.Exists("[data-fair-capped]").Should().BeFalse();
    }

    // ---- rows switch, basis ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task RowsSwitch_IsOnTheShiftsTabOnly_WithAriaCurrentOnTheActiveMode()
    {
        var view = ShiftsView();
        var page = await Tabs(view);
        var urls = K.UrlsFor(view, false);

        var links = page.Root.Single("nav[data-justice-rows]").Select("a");
        Texts(links).Should().Equal("People", "Desks");
        links.Select(a => a.Attr("aria-current")).Should().Equal("true", null);
        links.Select(a => a.Attr("href")).Should().Equal(urls.Rows(FairnessRowsMode.People), urls.Rows(FairnessRowsMode.Desks));

        var desks = await Tabs(ShiftsView(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks));
        desks.Root.Single("nav[data-justice-rows]").Select("a").Select(a => a.Attr("aria-current")).Should().Equal(null, "true");

        (await Tabs(K.ViewOf(FairnessTab.Chores, K.ChoresPeople()))).Root.Exists("[data-justice-rows]").Should().BeFalse();
        (await Tabs(K.ViewOf(FairnessTab.OnCall, K.OnCallPeople()))).Root.Exists("[data-justice-rows]").Should().BeFalse();
    }

    [Fact]
    public async Task RowsSwitch_WhenADeskIsSet_ShowsAnAllDesksLinkAndTheDeskCaption()
    {
        var table = K.ShiftsPeople() with { Title = new FairnessName(null, "Desk S", null) };
        var view = ShiftsView(table, deskId: 1);
        var page = await Tabs(view);

        var back = page.Root.Single("a[data-justice-all-desks]");
        back.Attr("href").Should().Be(K.UrlsFor(view, false).Rows(FairnessRowsMode.Desks));
        back.InnerText().Should().Contain("All desks").And.Contain("←");
        page.Root.Single("p.justice-desk-caption").InnerText().Should().Be("People of Desk S, compared with the whole molecule");

        (await Tabs(ShiftsView())).Root.Exists("a[data-justice-all-desks]").Should().BeFalse();
    }

    [Fact]
    public async Task BasisControl_IsShownForGroupTablesOnly_WithTheHelpLineOfTheActiveBasis()
    {
        var bySize = ShiftsView(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks);
        var page = await Tabs(bySize);
        var nav = page.Root.Single("nav[data-justice-basis]");
        var links = nav.Select("a");
        Texts(links).Should().Equal("By size", "Equal share");
        links.Select(a => a.Attr("aria-current")).Should().Equal("true", null);
        links.Select(a => a.Attr("href")).Should().Equal(K.UrlsFor(bySize, false).Basis(FairnessBasis.BySize), K.UrlsFor(bySize, false).Basis(FairnessBasis.EqualShare));
        page.Root.Single("p.justice-basis-help").InnerText().Should().Be("Each group's fair share follows its number of eligible people.");

        var equal = await Tabs(ShiftsView(K.ShiftsDesks(FairnessBasis.EqualShare), basis: FairnessBasis.EqualShare, rows: FairnessRowsMode.Desks));
        equal.Root.Single("nav[data-justice-basis]").Select("a").Select(a => a.Attr("aria-current")).Should().Equal(null, "true");
        equal.Root.Single("p.justice-basis-help").InnerText().Should().Be("Each group is expected to carry the same total, whatever its size.");
        page.Root.Single("nav[data-justice-basis]").Attr("aria-label").Should().Be("Fairness basis");
    }

    [Fact]
    public async Task BasisControl_OnAPersonTable_IsNotRendered_AndTheNoteAppearsOnlyWhenBasisWasInTheQuery()
    {
        var view = ShiftsView(basis: FairnessBasis.EqualShare);

        var without = await Tabs(view, basisInQuery: false);
        without.Root.Exists("[data-justice-basis]").Should().BeFalse();
        without.Root.Exists("p.justice-basis-note").Should().BeFalse();

        var with = await Tabs(view, basisInQuery: true);
        with.Root.Exists("[data-justice-basis]").Should().BeFalse("a person table has no basis choice");
        with.Root.Single("p.justice-basis-note").InnerText().Should().Be("Each row is one person, so everyone is compared with the same average.");
    }

    // ---- compare ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CompareControl_OffersFourOptions_WhenPreviousAndMonthEarlierDiffer()
    {
        var page = await Tabs(ShiftsView(period: Week));

        var select = page.Root.Single("form.justice-form--compare select[name=\"cmp\"]");
        var options = select.Select("option");
        options.Select(o => o.Attr("value")).Should().Equal("", "prev", "month", "custom");
        Texts(options).Should().Equal("No comparison", "Previous period", "Same dates a month earlier", "Custom dates");
        options.Select(o => o.Has("selected")).Should().Equal(true, false, false, false);
        page.Root.Single("form.justice-form--compare label").InnerText().Should().Be("Compare with");
    }

    [Fact]
    public async Task CompareControl_OffersThreeOptions_WhenPreviousEqualsMonthEarlier()
    {
        var page = await Tabs(ShiftsView());

        page.Root.Single("form.justice-form--compare select[name=\"cmp\"]").Select("option").Select(o => o.Attr("value")).Should().Equal("", "prev", "custom");
    }

    [Fact]
    public async Task CompareControl_PutsTheCustomDatesInsideADetailsElementInTheDrawer_AndInlineOnTheFullPage()
    {
        var custom = new FairnessCompare(FairnessCompareKind.Custom, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), false);

        var drawer = await Tabs(ShiftsView(customCompare: custom), drawer: true);
        var details = drawer.Root.Single("form.justice-form--compare details");
        details.Single("input[name=\"cmpFrom\"]").Attr("value").Should().Be("2026-09-01");
        details.Single("input[name=\"cmpTo\"]").Attr("value").Should().Be("2026-09-30");
        details.Single("input[name=\"cmpFrom\"]").Attr("type").Should().Be("date");
        details.Exists("button[type=\"submit\"]").Should().BeTrue();
        details.Single("summary").InnerText().Should().Contain("Custom dates");

        var full = await Tabs(ShiftsView(customCompare: custom));
        full.Root.Exists("form.justice-form--compare details").Should().BeFalse();
        full.Root.Single("form.justice-form--compare input[name=\"cmpFrom\"]").Attr("value").Should().Be("2026-09-01");
        full.Root.Single("form.justice-form--compare select[name=\"cmp\"] option[selected]").Attr("value").Should().Be("custom");
    }

    [Fact]
    public async Task CompareActive_ShowsAChipWithThePeriodAClearLinkAndTheSameGroupLine()
    {
        var view = ShiftsView(K.ShiftsPeople(compare: true), compare: true);
        var page = await Tabs(view);

        var chip = page.Root.Single(".justice-compare-active");
        chip.InnerText().Should().Contain("Compared with 1 Nov 2026–30 Nov 2026");
        var clear = chip.Single("a[data-justice-compare-clear]");
        clear.InnerText().Should().Be("Clear the comparison");
        clear.Attr("href").Should().Be(K.UrlsFor(view, false).Compare(null));
        page.Root.Single("p.justice-compare-note").InnerText().Should().Be("Both periods count today's eligible people.");
        page.Root.Single("form.justice-form--compare select[name=\"cmp\"] option[selected]").Attr("value").Should().Be("prev");

        (await Tabs(ShiftsView())).Root.Exists(".justice-compare-active").Should().BeFalse();
    }

    [Fact]
    public async Task CompareLengthNote_AppearsOnlyWhenTheTwoPeriodsDifferInLength()
    {
        var march = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 31), false);
        var february = new FairnessCompare(FairnessCompareKind.MonthEarlier, new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 28), false);
        var differ = await Tabs(ShiftsView(compare: true, period: march, customCompare: february));
        differ.Root.Single("p[data-fair-length-note]").InnerText().Should().Be("The two periods differ in length (31 vs 28 days); totals are not scaled.");

        var weekBefore = new FairnessCompare(FairnessCompareKind.Previous, new DateOnly(2026, 12, 6), new DateOnly(2026, 12, 12), false);
        var same = await Tabs(ShiftsView(compare: true, period: Week, customCompare: weekBefore));
        same.Root.Exists("[data-fair-length-note]").Should().BeFalse("seven days against seven days");
    }

    // ---- sentences ---------------------------------------------------------------------------------------------------------

    private static string[] Sentences(Rendered page) => page.Root.Select(".fair-summary").Select(p => p.InnerText()).ToArray();

    [Fact]
    public async Task GroupTables_UseTheGroupSentences_FairShareInsteadOfAverage()
    {
        var bySize = await Tabs(ShiftsView(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks));
        Sentences(bySize).Should().Equal("Above their fair share: Desk S (+7).");

        var equal = await Tabs(ShiftsView(K.ShiftsDesks(FairnessBasis.EqualShare), basis: FairnessBasis.EqualShare, rows: FairnessRowsMode.Desks));
        Sentences(equal).Should().Equal("Above their fair share: Desk L (+19).", $"Below their fair share: Desk S ({Minus}19).");

        var even = FairnessTestData.Table("g", FairnessUnit.Shifts, FairnessRowKind.Desk,
            [FairnessTestData.GroupRow("d1", 1, FairnessRowKind.Desk, "A", 5, 0, 5, 5m), FairnessTestData.GroupRow("d2", 2, FairnessRowKind.Desk, "B", 5, 0, 5, 5m)], isGroupTable: true);
        Sentences(await Tabs(ShiftsView(even, rows: FairnessRowsMode.Desks))).Should().Equal("Every group is close to its fair share.");
    }

    [Fact]
    public async Task ChoresBreadcrumb_ListsEveryLevelIncludingAnAutoSkippedOne_AndOnlyTheLastIsCurrent()
    {
        var breadcrumb = new[]
        {
            new FairnessCrumb(FairnessRowKind.JobType, null, new FairnessName("Justice_Breadcrumb_All", null, null), false),
            new FairnessCrumb(FairnessRowKind.JobType, 3, new FairnessName(null, "Engineering", null), true),
            new FairnessCrumb(FairnessRowKind.Molecule, 8, new FairnessName(null, "Molecule A", null), false),
        };
        var query = K.QueryFor(FairnessTab.Chores) with { Chores = new ChoresPath(3, 8, null) };
        var view = new FairnessView(query, new FairnessName(null, "Scope", null), [K.ChoresGroups()], breadcrumb, [], false);
        var page = await Tabs(view);
        var urls = K.UrlsFor(view, false);

        var nav = page.Root.Single("nav.justice-breadcrumb");
        nav.Attr("aria-label").Should().Be("Where you are");
        var items = nav.Select("li");
        Texts(items).Should().Equal("All job types", "Engineering", "Molecule A");
        items[0].Single("a").Attr("href").Should().Be(urls.Crumb(breadcrumb[0]));
        items[1].Exists("a").Should().BeFalse("an auto-skipped level goes straight on, so it is not a link");
        items[1].Has("data-fair-autoskipped").Should().BeTrue();
        items[2].Exists("a").Should().BeFalse();
        items[2].Attr("aria-current").Should().Be("page");
        items.Count(i => i.Has("aria-current")).Should().Be(1);

        (await Tabs(ShiftsView())).Root.Exists("nav.justice-breadcrumb").Should().BeFalse();
    }

    // ---- focus list --------------------------------------------------------------------------------------------------------

    private static FocusItem Hole(string kind, int? instance = 42, int? duty = null, int? user = null, string what = "ShiftType_NIGHT", int deficit = 2)
        => new(new UnfilledHole(kind, instance, new DateOnly(2026, 12, 18), "Fri 18 — fallback", deficit, null, 7, duty, user), new FairnessName(what, null, null), 5);

    [Fact]
    public async Task FocusList_KeepsTheExactClassesAndHoleAttributes()
    {
        var focus = new[] { Hole("shift"), Hole("chore", instance: null, user: 9, what: "x"), Hole("onduty", instance: null, duty: 1) };
        var page = await Tabs(ShiftsView(), drawer: true, host: "shifts", focus: focus);

        page.Root.Single("ul.justice-focus-list").Has("data-justice-focus-list").Should().BeTrue();
        var buttons = page.Root.Select("ul.justice-focus-list li button.justice-focus-list__item");
        buttons.Should().HaveCount(3);
        var shift = buttons[0];
        shift.Attr("type").Should().Be("button");
        shift.Attr("data-justice-hole-shift-instance").Should().Be("42");
        shift.Attr("data-justice-hole-date").Should().Be("2026-12-18");
        shift.Attr("data-justice-hole-kind").Should().Be("shift");
        shift.Attr("data-justice-hole-rowid").Should().Be("");
        shift.Attr("data-justice-hole-molecule-id").Should().Be("5");
        shift.Attr("data-justice-hole-duty-type").Should().Be("");
        var deficit = shift.Single("span.justice-focus-list__deficit");
        deficit.Attr("dir").Should().Be("ltr");
        deficit.InnerText().Should().Be("2");
        buttons[1].Attr("data-justice-hole-rowid").Should().Be("user-9");
        buttons[1].Attr("data-justice-hole-shift-instance").Should().Be("");
        buttons[2].Attr("data-justice-hole-rowid").Should().Be("dutytype-1");
        buttons[2].Attr("data-justice-hole-duty-type").Should().Be("1");
    }

    [Fact]
    public async Task FocusList_Label_IsTheLocalizedDatePlusTheLocalizedWhat_NotTheEnglishFallback()
    {
        var focus = new[] { Hole("shift") };
        var en = await Tabs(ShiftsView(), drawer: true, host: "shifts", focus: focus);
        en.Root.Single("span.justice-focus-list__label").InnerText().Should().Be("Fri 18 Dec — Night");

        var he = await Tabs(ShiftsView(), drawer: true, host: "shifts", focus: focus, culture: K.He());
        var label = he.Root.Single("span.justice-focus-list__label").InnerText();
        label.Should().Contain("—").And.NotContain("fallback");
        label.Should().NotContain("Night", "the shift type is named in the page language");
    }

    [Fact]
    public async Task FocusList_EmptyState_SaysSoPerHost_AndOnlyTheHostTabShowsAList()
    {
        var shifts = await Tabs(ShiftsView(), drawer: true, host: "shifts");
        shifts.Root.Single("li.justice-focus-list__empty").InnerText().Should().Contain("Everything's filled");

        var chores = await Tabs(K.ViewOf(FairnessTab.Chores, K.ChoresPeople()), drawer: true, host: "chores");
        chores.Root.Single("li.justice-focus-list__empty").InnerText().Should().Contain("No one below the average has a free day in this period.");

        var onCall = await Tabs(K.ViewOf(FairnessTab.OnCall, K.OnCallPeople()), drawer: true, host: "onduty");
        onCall.Root.Single("li.justice-focus-list__empty").InnerText().Should().Contain("Every on-call day in this period is covered.");

        var ownArea = await Tabs(K.ViewOf(FairnessTab.OnCall, K.OnCallPeople()), drawer: true, host: "onduty", ownAreaOnly: true);
        ownArea.Root.Single("p.justice-focus-note").InnerText().Should().Be("Gaps are listed for your own area only.");
        ownArea.Root.Exists("li.justice-focus-list__empty").Should().BeFalse("the note replaces the empty state");

        // the drawer was opened on Shifts but is looking at the Chores tab: no list there
        var elsewhere = await Tabs(K.ViewOf(FairnessTab.Chores, K.ChoresPeople()), drawer: true, host: "shifts");
        elsewhere.Root.Exists("[data-justice-focus-list]").Should().BeFalse();
        (await Tabs(ShiftsView())).Root.Exists("[data-justice-focus-list]").Should().BeFalse("the full page has no where-to-focus list");
    }

    // ---- summary sentences (section 4.4) ---------------------------------------------------------------------------------

    [Fact]
    public async Task SummarySentences_EnUS_MatchThePlanExamples()
    {
        Sentences(await Tabs(ShiftsView())).Should().Equal("Above the average (6.0): Dana (+4).", $"Below the average (6.0): Avi ({Minus}2), Noa ({Minus}2).");

        var g2c = FairnessTestData.PersonTable("g2c", FairnessUnit.Shifts, (1, "A", 5m), (2, "B", 3m), (3, "C", 3m), (4, "D", 3m));
        Sentences(await Tabs(ShiftsView(g2c))).Should().Equal("Everyone is close to the average (3.5).");

        var g2d = FairnessTestData.PersonTable("g2d", FairnessUnit.Shifts, (1, "A", 10m), (2, "B", 6m), (3, "C", 2m));
        Sentences(await Tabs(ShiftsView(g2d))).Should().Equal("Too few people to compare (3).");

        var more = K.ShiftsPeople() with
        {
            Summary = new FairnessSummary(FairnessSummaryKind.Outliers,
                [new FairnessMention("Dana", 4m), new FairnessMention("Avi", 3m), new FairnessMention("Noa", 3m)], [], 2, 0),
        };
        Sentences(await Tabs(ShiftsView(more))).Should().Equal("Above the average (6.0): Dana (+4), Avi (+3), Noa (+3), and 2 more.");

        var chores = await Tabs(K.ViewOf(FairnessTab.Chores, K.ChoresPeople()));
        Sentences(chores).Should().Equal($"Above the average (8.0h): A (+8h).", $"Below the average (8.0h): D ({Minus}8h).");
    }

    [Fact]
    public async Task SummarySentences_HeIL_UseTheHebrewTemplates_WithNamesAndNumbersIsolated()
    {
        var he = K.He();
        Sentences(await Tabs(ShiftsView(), culture: he)).Should().Equal("מעל הממוצע (6.0): Dana (+4).", $"מתחת לממוצע (6.0): Avi ({Minus}2), Noa ({Minus}2).");

        var g2c = FairnessTestData.PersonTable("g2c", FairnessUnit.Shifts, (1, "A", 5m), (2, "B", 3m), (3, "C", 3m), (4, "D", 3m));
        Sentences(await Tabs(ShiftsView(g2c), culture: he)).Should().Equal("כולם קרובים לממוצע (3.5).");

        var more = K.ShiftsPeople() with
        {
            Summary = new FairnessSummary(FairnessSummaryKind.Outliers, [new FairnessMention("Dana", 4m)], [], 2, 0),
        };
        Sentences(await Tabs(ShiftsView(more), culture: he)).Should().Equal("מעל הממוצע (6.0): Dana (+4), ועוד 2.");
        var page = await Tabs(ShiftsView(), culture: he);
        page.Root.Select(".fair-summary span[dir=\"ltr\"]").Select(s => s.InnerText()).Should().Contain("6.0").And.Contain("+4");
    }

    [Fact]
    public async Task Xss_AnOverOutlierNamedAsAnImgTag_IsEncodedInTheSentence_InEnglishAndHebrew()
    {
        const string name = "<img src=x onerror=alert(1)>";
        var view = ShiftsView(K.ShiftsPeople(danaName: name));

        foreach (var culture in new[] { K.En, K.He() })
        {
            var page = await Tabs(view, culture: culture);
            var summary = page.Root.Select(".fair-summary").First();
            page.Html.Should().Contain("<bdi>&lt;img src=x onerror=alert(1)&gt;</bdi>");
            page.Html.Should().NotContain("<img");
            summary.Single("bdi").InnerText().Should().Be(name);
            page.Root.Select("img").Should().BeEmpty();
            page.Root.Select("th[scope=\"row\"] bdi").Select(b => b.InnerText()).Should().Contain(name, "the table cell holds the same encoded name");
        }
    }

    [Fact]
    public async Task Xss_AnUnderPersonNamedAsAFormula_IsEncodedInTheSentence()
    {
        const string formula = "=cmd|' /C calc'!A0";
        var page = await Tabs(ShiftsView(K.ShiftsPeople(aviName: formula)));

        page.Html.Should().NotContain(formula, "the apostrophes are HTML-encoded, so the raw formula never reaches the page");
        page.Root.Select(".fair-summary bdi").Select(b => b.InnerText()).Should().Contain(formula);
        Sentences(page)[1].Should().Contain(formula);
    }

    // ---- scope, hooks ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task NoScope_RendersTheNoScopeText_AndNoTable()
    {
        var model = K.TabsModel(ShiftsView(), noScope: true);

        var page = await K.RenderTabsAsync(_renderer, model);

        page.Root.Single("p.justice-noscope").InnerText().Should().Be("You have no molecule or area to view here.");
        page.Root.Exists("table").Should().BeFalse();
        page.Root.Exists("ol.fair-clist").Should().BeFalse();
        page.Root.Exists(".fair-block").Should().BeFalse();
    }

    [Fact]
    public async Task OnlyTheFullPageFormsAutoSubmit_AndTheDrawerSelectsCarryTheFragmentHook()
    {
        var view = ShiftsView(period: Week);
        view = view with { JobTypeOptions = [new FairnessOption(7, "Techs"), new FairnessOption(8, "Operators")] };
        view = view with { Query = view.Query with { JobTypeId = 7 } };

        var full = await Tabs(view);
        full.Root.Select("form[data-fair-autosubmit]").Should().NotBeEmpty();
        full.Root.Select("select[data-justice-fragment-select]").Should().BeEmpty();
        full.Root.Select("select").Should().OnlyContain(s => s.IsInside("form[data-fair-autosubmit]"), "every select of the full page autosubmits");
        full.Root.Select("form").Should().OnlyContain(f => f.Attr("method") == "get");
        full.Root.Select("a[data-justice-fragment-link]").Should().BeEmpty();

        var drawer = await Tabs(view, drawer: true, host: "shifts");
        drawer.Root.Select("[data-fair-autosubmit]").Should().BeEmpty("an autosubmitting form would navigate the calendar away");
        // the drawer's "Sort by" select reorders the rows in place (justice.js); it never reloads the fragment, so it is not a fragment select
        var selects = drawer.Root.Select("select").Where(s => !s.Has("data-fair-sort-select")).ToList();
        selects.Should().NotBeEmpty();
        selects.Should().OnlyContain(s => s.Has("data-justice-fragment-select"));
        drawer.Root.Select("nav.justice-tabs__nav a").Should().OnlyContain(a => a.Has("data-justice-fragment-link"));
        drawer.Root.Select("a.justice-period__kind").Should().OnlyContain(a => a.Has("data-justice-fragment-link"));
        drawer.Root.Single("form.justice-form--compare input[name=\"handler\"]").Attr("value").Should().Be("Fragment");
        drawer.Root.Single("form.justice-form--compare input[name=\"host\"]").Attr("value").Should().Be("shifts");
    }

    [Fact]
    public async Task ScopePickers_AreOnTheFullPageOnly_AndTheJobTypeSelectIsOnShifts()
    {
        var view = ShiftsView() with { JobTypeOptions = [new FairnessOption(7, "Techs"), new FairnessOption(8, "Operators")] };
        view = view with { Query = view.Query with { JobTypeId = 8 } };

        var full = await Tabs(view);
        var molecules = full.Root.Single("form.justice-form--scope select[name=\"mol\"]").Select("option");
        molecules.Select(o => o.Attr("value")).Should().Equal("1", "2");
        molecules.Select(o => o.Has("selected")).Should().Equal(true, false);
        Texts(molecules).Should().Equal("Molecule One", "Molecule Two");
        var jobTypes = full.Root.Single("form.justice-form--jt select[name=\"jt\"]").Select("option");
        Texts(jobTypes).Should().Equal("Techs", "Operators");
        jobTypes.Select(o => o.Has("selected")).Should().Equal(false, true);

        var chores = await Tabs(K.ViewOf(FairnessTab.Chores, K.ChoresPeople()));
        chores.Root.Single("form.justice-form--scope select[name=\"area\"]").Select("option").Select(o => o.Attr("value")).Should().Equal("1");
        chores.Root.Exists("form.justice-form--jt").Should().BeFalse();

        var drawer = await Tabs(view, drawer: true, host: "shifts");
        drawer.Root.Exists("form.justice-form--scope").Should().BeFalse("the drawer follows the calendar's own scope");
        drawer.Root.Exists("form.justice-form--jt select[name=\"jt\"]").Should().BeTrue();
    }

    [Fact]
    public async Task TheCsvLinkIsOnTheFullPage_AndOpenFullViewIsInTheDrawer()
    {
        var view = ShiftsView(compare: true);
        var urls = K.UrlsFor(view, false);

        var full = await Tabs(view);
        full.Root.Single("a[data-justice-csv]").Attr("href").Should().Be(urls.Csv());
        full.Root.Single("a[data-justice-csv]").InnerText().Should().Be("Export CSV");
        full.Root.Exists("a[data-justice-open-full]").Should().BeFalse();

        var drawer = await Tabs(view, drawer: true, host: "shifts");
        var open = drawer.Root.Single("a[data-justice-open-full]");
        open.Attr("href").Should().Be(K.UrlsFor(view, true, "shifts").FullView());
        open.Attr("href").Should().NotContain("handler=").And.NotContain("host=");
        open.InnerText().Should().Be("Open full Justice view");
        drawer.Root.Exists("a[data-justice-csv]").Should().BeFalse();
    }

    [Fact]
    public async Task NoShellPartialHoldsARequireGrantTag_SoTheSamePartialServesThePageAndTheDrawer()
    {
        var full = await Tabs(ShiftsView());
        var drawer = await Tabs(ShiftsView(), drawer: true, host: "shifts");

        foreach (var file in new[] { "_JusticeTabs.cshtml", "_JusticeTable.cshtml", "_JusticeFocusList.cshtml" })
        {
            var source = CssTestHelpers.ReadRepoFile("Pages", "Shared", "Justice", file);
            source.Should().NotContain("require-grant", "a shared partial renders in the drawer and on the page; the page model decides who may see it");
        }
        full.Html.Should().NotContain("require-grant");
        drawer.Html.Should().NotContain("require-grant");
    }
}
