using System.Globalization;
using ShiftManager.Models;
using ShiftManager.Pages.Shared.Justice;
using ShiftManager.Services;
using ShiftManager.Tests.UnitTests.Services.Justice;

namespace ShiftManager.Tests.Helpers;

/// <summary>A rendered partial: the raw HTML and its parsed tree.</summary>
internal sealed record Rendered(string Html, MarkupNode Root)
{
    /// <summary>The row block of a DomId (<c>tbody.fair-item</c> on the full page, <c>li.fair-crow</c> in the drawer).</summary>
    public MarkupNode Row(string domId) => Root.Single($"[data-fair-row=\"{domId}\"]");

    /// <summary>The text of a numeric cell: the <c>.fair-num</c> inside it (the Total cell) or the whole cell.</summary>
    public static string Cell(MarkupNode row, string col)
    {
        var cell = row.Single($"td[data-fair-col=\"{col}\"]");
        var num = cell.First(".fair-num");
        return (num ?? cell).InnerText();
    }
}

/// <summary>
/// Hand-built golden <see cref="FairnessView"/>s for the B2 render tests (plan 10, section 7.4: G2a, G3, G4, G5, G6) and the
/// helpers that render the two shared partials. Every figure here is the hand-computed golden number, never a builder
/// output; <see cref="FairnessMath"/> derives only what a builder would derive (averages, flags, summary, scale).
/// </summary>
internal static class JusticeRenderKit
{
    public const string TableView = "~/Pages/Shared/Justice/_JusticeTable.cshtml";
    public const string TabsView = "~/Pages/Shared/Justice/_JusticeTabs.cshtml";

    public static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    /// <summary>he-IL with a comma decimal separator (the machine-setting trap the invariant number formats must survive).</summary>
    public static CultureInfo He()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("he-IL").Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        return culture;
    }

    public static readonly FairnessCompare PreviousMonth =
        new(FairnessCompareKind.Previous, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false);

    public static readonly ShiftBucket[] Buckets = [ShiftBucket.Morning, ShiftBucket.Afternoon, ShiftBucket.Middle, ShiftBucket.Night, ShiftBucket.Other];

    // ---- rendering ---------------------------------------------------------------------------------------------

    public static JusticeUrls UrlsFor(FairnessView view, bool forDrawer, string? host = null, bool basisInQuery = false)
        => new(view.Query, forDrawer, host ?? (forDrawer ? HostOf(view.Query.Tab) : null), view.Breadcrumb, basisInQuery);

    public static string HostOf(FairnessTab tab) => tab switch { FairnessTab.Chores => "chores", FairnessTab.OnCall => "onduty", _ => "shifts" };

    public static async Task<Rendered> RenderTableAsync(RazorPartialRenderer renderer, FairnessView view, FairnessTable? table = null,
        bool forDrawer = false, CultureInfo? culture = null)
    {
        var model = new JusticeTableModel(view, table ?? view.Tables[0], forDrawer, UrlsFor(view, forDrawer));
        var html = await renderer.RenderAsync(TableView, model, culture ?? En);
        return new Rendered(html, Markup.Parse(html));
    }

    public static async Task<Rendered> RenderTabsAsync(RazorPartialRenderer renderer, JusticeTabsViewModel model, CultureInfo? culture = null)
    {
        var html = await renderer.RenderAsync(TabsView, model, culture ?? En);
        return new Rendered(html, Markup.Parse(html));
    }

    public static JusticeTabsViewModel TabsModel(FairnessView view, bool forDrawer = false, string? host = null, bool basisInQuery = false,
        IReadOnlyList<FocusItem>? focus = null, bool focusOwnAreaOnly = false, bool noScope = false)
        => new()
        {
            View = view,
            ForDrawer = forDrawer,
            Urls = UrlsFor(view, forDrawer, host, basisInQuery),
            HostKind = forDrawer ? host ?? HostOf(view.Query.Tab) : null,
            Focus = focus ?? [],
            FocusOwnAreaOnly = focusOwnAreaOnly,
            NoScope = noScope,
            MoleculeOptions = [new JusticeScopeOption(1, "Molecule One", true), new JusticeScopeOption(2, "Molecule Two", false)],
            AreaOptions = [new JusticeScopeOption(1, "Area One", true)],
        };

    // ---- views -------------------------------------------------------------------------------------------------

    public static FairnessQuery QueryFor(FairnessTab tab, bool compare = false, FairnessBasis basis = FairnessBasis.BySize,
        FairnessRowsMode rows = FairnessRowsMode.People, int? deskId = null, FairnessPeriod? period = null)
        => new(tab, period ?? FairnessTestData.December, MoleculeId: tab == FairnessTab.Shifts ? 1 : null, JobTypeId: null, AreaId: 1,
            Chores: tab == FairnessTab.Chores ? new ChoresPath(null, null, null) : null, Basis: basis, Rows: rows, DeskId: deskId,
            Compare: compare ? PreviousMonth : null);

    public static FairnessView ViewOf(FairnessTab tab, FairnessTable table, bool compare = false, FairnessBasis basis = FairnessBasis.BySize,
        FairnessRowsMode rows = FairnessRowsMode.People, int? deskId = null, FairnessPeriod? period = null)
        => new(QueryFor(tab, compare, basis, rows, deskId, period), new FairnessName(null, "Scope", null), [table], [], [], false);

    // ---- G2a / G4: Shifts, people ------------------------------------------------------------------------------

    private static FairnessRow Person(int id, string name, (int d, int p) morning, (int d, int p) night, decimal average, bool flags,
        FairnessRowThen? then = null, IReadOnlyList<FairnessDetail>? details = null)
    {
        decimal MorningTotal = 12m, NightTotal = 12m;
        var cells = new List<FairnessCell>
        {
            FairnessMath.PersonCell(ShiftBucket.Morning, morning.d, morning.p, MorningTotal, 4, flags),
            FairnessMath.PersonCell(ShiftBucket.Afternoon, 0, 0, 0m, 4, flags),
            FairnessMath.PersonCell(ShiftBucket.Middle, 0, 0, 0m, 4, flags),
            FairnessMath.PersonCell(ShiftBucket.Night, night.d, night.p, NightTotal, 4, flags),
            FairnessMath.PersonCell(ShiftBucket.Other, 0, 0, 0m, 4, flags),
        };
        var done = morning.d + night.d;
        var planned = morning.p + night.p;
        var row = FairnessTestData.PersonRow(id, name, done, planned, average, FairnessMath.Flag(done + planned, average, FairnessUnit.Shifts, flags), cells, then);
        return row with { Details = details ?? [] };
    }

    /// <summary>G2a: Dana 10 (+4, over), Gil 6, Avi 4 and Noa 4 (under); average 6.0. With <paramref name="compare"/>: G4 (then 7, 6, 5, 0; average then 4.5).</summary>
    public static FairnessTable ShiftsPeople(bool compare = false, string danaName = "Dana", string aviName = "Avi")
    {
        FairnessRowThen? Then(decimal total, decimal change, params FairnessCell[] cells) => compare ? new FairnessRowThen(total, 4.5m, change, cells) : null;
        var dana = Person(1, danaName, (5, 1), (2, 2), 6m, true,
            Then(7, 3, FairnessTestData.Cell(ShiftBucket.Morning, 4, 0), FairnessTestData.Cell(ShiftBucket.Night, 3, 0)),
            [new FairnessDetail(ShiftBucket.Morning, "Morning shift", 5, 1), new FairnessDetail(ShiftBucket.Night, "Night shift", 2, 2)]);
        var gil = Person(2, "Gil", (3, 0), (3, 0), 6m, true, Then(6, 0, FairnessTestData.Cell(ShiftBucket.Morning, 3, 0), FairnessTestData.Cell(ShiftBucket.Night, 3, 0)),
            [new FairnessDetail(ShiftBucket.Morning, "Morning shift", 3, 0), new FairnessDetail(ShiftBucket.Night, "Night shift", 3, 0)]);
        var avi = Person(3, aviName, (1, 0), (2, 1), 6m, true, Then(5, -1, FairnessTestData.Cell(ShiftBucket.Morning, 2, 0), FairnessTestData.Cell(ShiftBucket.Night, 3, 0)),
            [new FairnessDetail(ShiftBucket.Morning, "Morning shift", 1, 0), new FairnessDetail(ShiftBucket.Night, "Night shift", 2, 1)]);
        var noa = Person(4, "Noa", (2, 0), (2, 0), 6m, true, Then(0, 4),
            [new FairnessDetail(ShiftBucket.Morning, "Morning shift", 2, 0), new FairnessDetail(ShiftBucket.Night, "Night shift", 2, 0)]);
        var then = compare ? new FairnessTableThen(PreviousMonth, 18m, 4.5m, null) : null;
        return FairnessTestData.Table("shifts-people", FairnessUnit.Shifts, FairnessRowKind.Person, [dana, gil, avi, noa], false, then: then)
            with { BreakdownColumns = Buckets, Title = new FairnessName(null, "People", null) };
    }

    // ---- G3 / G3c / G4: Shifts, desks --------------------------------------------------------------------------

    /// <summary>G3: desk S (7 people, 35 = 30 + 5) and desk L (20 people, 73 = 60 + 13) plus the greyed desk Z (G3c); G4 then 28 / 80 with compare.</summary>
    public static FairnessTable ShiftsDesks(FairnessBasis basis, bool compare = false)
    {
        const int levelPeople = 27, groups = 2;
        decimal Level(ShiftBucket b) => b == ShiftBucket.Morning ? 70m : b == ShiftBucket.Night ? 38m : 0m;
        FairnessCell Cell(ShiftBucket b, int d, int p, int people) => FairnessMath.GroupCell(b, d, p, basis, Level(b), levelPeople, groups, people, true);
        List<FairnessCell> Cells(int people, (int d, int p) morning, (int d, int p) night) =>
        [
            Cell(ShiftBucket.Morning, morning.d, morning.p, people), Cell(ShiftBucket.Afternoon, 0, 0, people), Cell(ShiftBucket.Middle, 0, 0, people),
            Cell(ShiftBucket.Night, night.d, night.p, people), Cell(ShiftBucket.Other, 0, 0, people),
        ];
        var sExpected = FairnessMath.Expected(basis, 108m, levelPeople, groups, 7);
        var lExpected = FairnessMath.Expected(basis, 108m, levelPeople, groups, 20);
        FairnessRowThen? Then(decimal total, decimal expectedThen, decimal change) => compare ? new FairnessRowThen(total, expectedThen, change, []) : null;
        var s = FairnessTestData.GroupRow("d1", 1, FairnessRowKind.Desk, "Desk S", 30, 5, 7, sExpected,
                FairnessMath.GroupFlag(35, sExpected, FairnessUnit.Shifts, true, 7), Cells(7, (17, 3), (13, 2)),
                then: Then(28, basis == FairnessBasis.BySize ? 28m : 54m, 7))
            with
            {
                IsDrillable = true,
                Details = [new FairnessDetail(ShiftBucket.Morning, "Morning shift", 17, 3), new FairnessDetail(ShiftBucket.Night, "Night shift", 13, 2)],
            };
        var l = FairnessTestData.GroupRow("d2", 2, FairnessRowKind.Desk, "Desk L", 60, 13, 20, lExpected,
                FairnessMath.GroupFlag(73, lExpected, FairnessUnit.Shifts, true, 20), Cells(20, (43, 7), (17, 6)),
                then: Then(80, basis == FairnessBasis.BySize ? 80m : 54m, -7))
            with
            {
                IsDrillable = true,
                Details = [new FairnessDetail(ShiftBucket.Morning, "Morning shift", 43, 7), new FairnessDetail(ShiftBucket.Night, "Night shift", 17, 6)],
            };
        var z = FairnessTestData.GroupRow("d3", 3, FairnessRowKind.Desk, "Desk Z", 0, 0, 0, 0m) with { IsDrillable = true };
        var then = compare ? new FairnessTableThen(PreviousMonth, 108m, 4m, 54m) : null;
        return FairnessTestData.Table("shifts-desks", FairnessUnit.Shifts, FairnessRowKind.Desk, [s, l, z], true, basis: basis, then: then)
            with { BreakdownColumns = Buckets, Title = new FairnessName(null, "Desks", null) };
    }

    // ---- G5: Chores --------------------------------------------------------------------------------------------

    /// <summary>G5: A 16.0h (2 chores) over, B and C 8.0h, D 0.0h under; E (8.0h) is not a chore-doer and sits under "Not doing chores".</summary>
    public static FairnessTable ChoresPeople(bool compare = false)
    {
        FairnessRowThen? Then(decimal total, decimal change) => compare ? new FairnessRowThen(total, 120m, change, []) : null;
        FairnessRow P(int id, string name, decimal minutes, int items, decimal thenTotal, decimal change)
            => FairnessTestData.PersonRow(id, name, minutes, 0m, 480m, FairnessMath.Flag(minutes, 480m, FairnessUnit.Minutes, true), then: Then(thenTotal, change))
                with { ItemCount = items };
        var rows = new[] { P(1, "A", 960m, 2, 480m, 480m), P(2, "B", 480m, 1, 0m, 480m), P(3, "C", 480m, 1, 0m, 480m), P(4, "D", 0m, 0, 0m, 0m) };
        var notCounted = new[] { FairnessTestData.PersonRow(5, "E", 480m, 0m, 0m, then: compare ? new FairnessRowThen(0m, 0m, 480m, []) : null) with { ItemCount = 1 } };
        var then = compare ? new FairnessTableThen(PreviousMonth, 480m, 120m, null) : null;
        return FairnessTestData.Table("chores-people", FairnessUnit.Minutes, FairnessRowKind.Person, rows, false, notCounted, then: then)
            with { Title = new FairnessName(null, "Chores", null) };
    }

    /// <summary>The section 5.2 chores group example: desk X 5 doers, 40.0h (5 chores), 8.0h each, fair share 32.0h, +8.0h (+25%); desk Y 5 doers, 24.0h.</summary>
    public static FairnessTable ChoresGroups(bool compare = false)
    {
        FairnessRowThen? Then(decimal total, decimal change) => compare ? new FairnessRowThen(total, 1000m, change, []) : null;
        var x = FairnessTestData.GroupRow("d1", 1, FairnessRowKind.Desk, "Desk X", 2400m, 0m, 5, 1920m, FairnessDirectionOf(2400m, 1920m, 5), then: Then(1200m, 1200m)) with { ItemCount = 5, IsDrillable = true };
        var y = FairnessTestData.GroupRow("d2", 2, FairnessRowKind.Desk, "Desk Y", 1440m, 0m, 5, 1920m, FairnessDirectionOf(1440m, 1920m, 5), then: Then(800m, 640m)) with { ItemCount = 4, IsDrillable = true };
        var then = compare ? new FairnessTableThen(PreviousMonth, 2000m, 200m, 1000m) : null;
        return FairnessTestData.Table("chores-groups", FairnessUnit.Minutes, FairnessRowKind.Desk, [x, y], true, then: then)
            with { Title = new FairnessName(null, "Desks", null), NotCountedPeople = 1 };
    }

    private static FlagDirection FairnessDirectionOf(decimal total, decimal expected, int people)
        => FairnessMath.GroupFlag(total, expected, FairnessUnit.Minutes, true, people);

    // ---- G6: On-call -------------------------------------------------------------------------------------------

    /// <summary>G6: pool of 7 (P2, P3, P5, P8, P9, P10, P12), average 1.0 day, P10 2 = 1 + 1, P8 0; P4 and P11 are "Switched off". G6b compare: then Σ 2, average 0.3.</summary>
    public static FairnessTable OnCallPeople(bool compare = false)
    {
        FairnessRowThen? Then(decimal total, decimal change) => compare ? new FairnessRowThen(total, 2m / 7m, change, []) : null;
        FairnessRow P(int id, string name, decimal done, decimal planned, decimal thenTotal)
            => FairnessTestData.PersonRow(id, name, done, planned, 1m, FairnessDirectionOfDays(done + planned), then: Then(thenTotal, done + planned - thenTotal));
        var rows = new[]
        {
            P(2, "P2", 1, 0, 2), P(3, "P3", 0, 1, 0), P(5, "P5", 1, 0, 0), P(8, "P8", 0, 0, 0), P(9, "P9", 1, 0, 0), P(10, "P10", 1, 1, 0), P(12, "P12", 1, 0, 0),
        };
        var off = new[] { FairnessTestData.PersonRow(4, "P4", 1, 0, 0m), FairnessTestData.PersonRow(11, "P11", 0, 1, 0m) };
        var then = compare ? new FairnessTableThen(PreviousMonth, 2m, 2m / 7m, null) : null;
        return FairnessTestData.Table("oncall-hakam", FairnessUnit.Days, FairnessRowKind.Person, rows, false, off, then: then)
            with { Title = new FairnessName("Hakam", null, null), NotCountedCollapsed = true };
    }

    private static FlagDirection FairnessDirectionOfDays(decimal total) => FairnessMath.Flag(total, 1m, FairnessUnit.Days, true);

    /// <summary>An on-call molecule level: molecule A is locked (4 people, 6 = 4 + 2 days, 1.5 each, +2.0, +50%); molecule B is open but has no drill.</summary>
    public static FairnessTable OnCallMolecules()
    {
        var a = FairnessTestData.GroupRow("m1", 1, FairnessRowKind.Molecule, "Alpha", 4m, 2m, 4, 4m, FairnessDirection(6m, 4m)) with { IsLocked = true, IsDrillable = false };
        var b = FairnessTestData.GroupRow("m2", 2, FairnessRowKind.Molecule, "Beta", 2m, 0m, 4, 4m, FairnessDirection(2m, 4m)) with { IsLocked = false, IsDrillable = false };
        return FairnessTestData.Table("oncall-molecules", FairnessUnit.Days, FairnessRowKind.Molecule, [a, b], true)
            with { Title = new FairnessName("Hakam", null, null) };
    }

    private static FlagDirection FairnessDirection(decimal total, decimal expected) => FairnessMath.GroupFlag(total, expected, FairnessUnit.Days, true, 4);
}
