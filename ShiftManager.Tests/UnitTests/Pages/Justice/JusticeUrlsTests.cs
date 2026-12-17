using System.Web;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Pages.Shared.Justice;
using ShiftManager.Services;
using ShiftManager.Tests.UnitTests.Services.Justice;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B2, plan 10 section 5.1: <see cref="JusticeUrls"/> is the ONLY place a Justice link is built. One instance holds the
/// resolved state of the request; every method returns the link to a changed copy of it. These are plain unit tests (no
/// page, no database): every method, the round trip of every parameter, <c>basis</c> and the compare state kept across every link
/// kind, <c>rows</c> / <c>desk</c> dropped when the Shifts tab is left, the tokens (never enum names) and <c>cjt=0</c>.
/// </summary>
public sealed class JusticeUrlsTests
{
    private const string Page = "/Admin/Analytics";

    private static readonly FairnessPeriod Dec = FairnessTestData.December;
    private static readonly FairnessCompare Nov = new(FairnessCompareKind.Previous, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false);

    private sealed record Link(string Path, IReadOnlyDictionary<string, string> Query)
    {
        public string? this[string key] => Query.TryGetValue(key, out var v) ? v : null;
        public bool Has(string key) => Query.ContainsKey(key);
    }

    private static Link Read(string? url)
    {
        url.Should().NotBeNull();
        var q = url!.IndexOf('?', StringComparison.Ordinal);
        var path = q < 0 ? url : url[..q];
        var parsed = q < 0 ? new System.Collections.Specialized.NameValueCollection() : HttpUtility.ParseQueryString(url[(q + 1)..]);
        var query = new Dictionary<string, string>();
        foreach (string? key in parsed)
        {
            key.Should().NotBeNull();
            parsed.GetValues(key)!.Should().HaveCount(1, "a parameter must not repeat: " + key);
            query[key!] = parsed[key]!;
        }
        return new Link(path, query);
    }

    private static FairnessQuery Shifts(FairnessPeriod? period = null, FairnessBasis basis = FairnessBasis.BySize, FairnessRowsMode rows = FairnessRowsMode.People,
        int? desk = null, FairnessCompare? compare = null, int? jt = 7, int? fmol = null)
        => new(FairnessTab.Shifts, period ?? Dec, MoleculeId: 5, JobTypeId: jt, AreaId: 2, Chores: null, PreferredMoleculeId: fmol, Basis: basis, Rows: rows, DeskId: desk, Compare: compare);

    private static FairnessQuery Chores(ChoresPath path, FairnessBasis basis = FairnessBasis.BySize, FairnessCompare? compare = null, FairnessPeriod? period = null)
        => new(FairnessTab.Chores, period ?? Dec, MoleculeId: null, JobTypeId: null, AreaId: 2, Chores: path, PreferredMoleculeId: 5, Basis: basis, Compare: compare);

    private static FairnessQuery OnCall(FairnessBasis basis = FairnessBasis.BySize, FairnessCompare? compare = null)
        => new(FairnessTab.OnCall, Dec, MoleculeId: null, JobTypeId: null, AreaId: 2, Chores: null, PreferredMoleculeId: 5, Basis: basis, Compare: compare);

    private static FairnessRow Desk(int id) => FairnessTestData.GroupRow("d" + id, id, FairnessRowKind.Desk, "Desk", 3, 1, 4, 4m) with { IsDrillable = true };
    private static FairnessRow Group(FairnessRowKind kind, int id) => FairnessTestData.GroupRow("g" + id, id, kind, "Group", 3, 1, 4, 4m) with { IsDrillable = true };

    private static FairnessCrumb Crumb(FairnessRowKind level, int? id, bool skipped = false) => new(level, id, new FairnessName(null, level.ToString(), null), skipped);

    // ---- 1 ----

    [Fact]
    public void TabOfHost_MapsEveryHostValue_AndAnUnknownOneIsShifts()
    {
        JusticeUrls.TabOfHost("shifts").Should().Be(FairnessTab.Shifts);
        JusticeUrls.TabOfHost("chores").Should().Be(FairnessTab.Chores);
        JusticeUrls.TabOfHost("onduty").Should().Be(FairnessTab.OnCall, "the calendar kind is onduty, the tab token is oncall");
        JusticeUrls.TabOfHost("ONDUTY").Should().Be(FairnessTab.OnCall);
        JusticeUrls.TabOfHost("zzz").Should().Be(FairnessTab.Shifts);
        JusticeUrls.TabOfHost(null).Should().Be(FairnessTab.Shifts);
        JusticeUrls.IsKnownHost("onduty").Should().BeTrue();
        JusticeUrls.IsKnownHost("oncall").Should().BeFalse("oncall is a tab token, not a host");
        JusticeUrls.IsKnownHost(null).Should().BeFalse();
    }

    // ---- 2 ----

    [Fact]
    public void FullPageLinks_CarryNoHandlerHostOrFmol_AndTheFormsKeepTheState()
    {
        var urls = new JusticeUrls(Shifts(fmol: 5), forDrawer: false);

        foreach (var link in new[] { urls.Self(), urls.Tab(FairnessTab.Chores), urls.Period(FairnessPeriodKind.Week), urls.Prev()!, urls.Next()!, urls.Basis(FairnessBasis.EqualShare), urls.Rows(FairnessRowsMode.Desks), urls.Compare(FairnessCompareKind.Previous) })
        {
            var read = Read(link);
            read.Path.Should().Be(Page);
            read.Has("handler").Should().BeFalse();
            read.Has("host").Should().BeFalse();
            read.Has("fmol").Should().BeFalse("fmol belongs to the drawer's start state only");
        }

        urls.FormAction().Should().Be(Page);
        var fields = urls.FormFields().ToDictionary(f => f.Key, f => f.Value);
        fields["tab"].Should().Be("shifts");
        fields["mol"].Should().Be("5");
        fields["jt"].Should().Be("7");
        fields["period"].Should().Be("month");
        fields["from"].Should().Be("2026-12-01");
        fields.Should().NotContainKey("handler");
        urls.FormFields("period", "from", "to").Select(f => f.Key).Should().NotContain(["period", "from", "to"], "a form's own controls are not repeated as hidden fields");
    }

    // ---- 3 ----

    [Fact]
    public void DrawerLinks_CarryHandlerHostAndFmol_OnEveryLink()
    {
        var urls = new JusticeUrls(Shifts(fmol: 5), forDrawer: true, host: "shifts");

        foreach (var link in new[] { urls.Self(), urls.Tab(FairnessTab.Chores), urls.Tab(FairnessTab.OnCall), urls.Period(FairnessPeriodKind.Week), urls.Prev()!, urls.Next()!, urls.Basis(FairnessBasis.EqualShare), urls.Rows(FairnessRowsMode.Desks), urls.Compare(FairnessCompareKind.Previous), urls.Drill(Desk(3))! })
        {
            var read = Read(link);
            read.Path.Should().Be(Page);
            read["handler"].Should().Be("Fragment");
            read["host"].Should().Be("shifts");
            read["fmol"].Should().Be("5");
        }

        var fields = urls.FormFields().ToDictionary(f => f.Key, f => f.Value);
        fields["handler"].Should().Be("Fragment");
        fields["host"].Should().Be("shifts");
        fields["fmol"].Should().Be("5");
        new JusticeUrls(Shifts(), forDrawer: true, host: "zzz").Self().Should().NotContain("host=", "only a known host is written");
    }

    // ---- 4 ----

    [Fact]
    public void FullView_HasNoHandlerHostOrFmol_AndTheResolvedState()
    {
        var urls = new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, rows: FairnessRowsMode.Desks, compare: Nov, fmol: 5), forDrawer: true, host: "shifts");

        urls.FullView().Should().Be("/Admin/Analytics?tab=shifts&mol=5&jt=7&rows=desks&period=month&from=2026-12-01&basis=equalshare&cmp=prev");

        var chores = new JusticeUrls(Chores(new ChoresPath(3, 8, null)), forDrawer: true, host: "chores");
        Read(chores.FullView()).Query.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["tab"] = "chores", ["area"] = "2", ["cjt"] = "3", ["cmol"] = "8", ["period"] = "month", ["from"] = "2026-12-01",
        });
    }

    // ---- 5 ----

    [Fact]
    public void Csv_UsesTheExportHandler_AndNoHostOrFmol()
    {
        var urls = new JusticeUrls(Shifts(compare: Nov, fmol: 5), forDrawer: true, host: "shifts");

        var read = Read(urls.Csv());

        read.Path.Should().Be(Page);
        read["handler"].Should().Be("ExportCsv");
        read.Has("host").Should().BeFalse();
        read.Has("fmol").Should().BeFalse();
        read["tab"].Should().Be("shifts");
        read["cmp"].Should().Be("prev", "the CSV exports the compare columns too");
    }

    // ---- 6 ----

    [Fact]
    public void Tab_SwitchDropsTabSpecificParams_AndKeepsPeriodBasisAndCompare()
    {
        var urls = new JusticeUrls(Shifts(PeriodOf(FairnessPeriodKind.Week, 2026, 12, 13, 19), FairnessBasis.EqualShare, FairnessRowsMode.People, desk: 9, compare: Nov, fmol: 5), forDrawer: true, host: "shifts");

        var chores = Read(urls.Tab(FairnessTab.Chores));
        chores["tab"].Should().Be("chores");
        chores["area"].Should().Be("2");
        chores["fmol"].Should().Be("5", "the Chores start state is derived from fmol");
        foreach (var gone in new[] { "mol", "jt", "rows", "desk", "cjt", "cmol", "cdesk" }) chores.Has(gone).Should().BeFalse(gone + " belongs to the Shifts tab");
        chores["period"].Should().Be("week");
        chores["from"].Should().Be("2026-12-13");
        chores["basis"].Should().Be("equalshare");
        chores["cmp"].Should().Be("prev");

        var onCall = Read(urls.Tab(FairnessTab.OnCall));
        onCall["tab"].Should().Be("oncall");
        onCall["area"].Should().Be("2");
        onCall["fmol"].Should().Be("5", "fmol is kept so the focus list still works when the host is On-call");
        onCall["basis"].Should().Be("equalshare");

        var same = Read(urls.Tab(FairnessTab.Shifts));
        same["mol"].Should().Be("5", "choosing the tab you are on changes nothing");
        same["desk"].Should().Be("9");
        same.Has("area").Should().BeFalse("a Shifts link with a molecule does not repeat the area");

        // to Shifts from Chores / On-call: no molecule is chosen here, so the area travels for the handler's "first accessible molecule of the area" fallback
        var chooseFromChores = Read(new JusticeUrls(Chores(new ChoresPath(0, 8, 11)), forDrawer: true, host: "chores").Tab(FairnessTab.Shifts));
        chooseFromChores["tab"].Should().Be("shifts");
        chooseFromChores["area"].Should().Be("2", "Chores -> Shifts keeps the area (plan 5.2)");
        chooseFromChores.Has("mol").Should().BeFalse();
        foreach (var gone in new[] { "cjt", "cmol", "cdesk" }) chooseFromChores.Has(gone).Should().BeFalse(gone + " belongs to the Chores tab");
        chooseFromChores["fmol"].Should().Be("5", "fmol is kept so the handler can start from it");

        var chooseFromOnCall = Read(new JusticeUrls(OnCall(), forDrawer: true, host: "onduty").Tab(FairnessTab.Shifts));
        chooseFromOnCall["tab"].Should().Be("shifts");
        chooseFromOnCall["area"].Should().Be("2", "On-call -> Shifts keeps the area (plan 5.2)");
        chooseFromOnCall.Has("mol").Should().BeFalse();
    }

    // ---- 7 ----

    [Fact]
    public void Period_WritesTokens_NeverEnumNames()
    {
        var urls = new JusticeUrls(Shifts(PeriodOf(FairnessPeriodKind.Week, 2026, 12, 13, 19)), forDrawer: false);

        Read(urls.Period(FairnessPeriodKind.TwoWeeks))["period"].Should().Be("2weeks");
        Read(urls.Period(FairnessPeriodKind.Week))["period"].Should().Be("week");
        Read(urls.Period(FairnessPeriodKind.Month))["period"].Should().Be("month");
        Read(urls.Period(FairnessPeriodKind.TwoWeeks))["from"].Should().Be("2026-12-13", "the same from, a new kind");
        urls.Period(FairnessPeriodKind.TwoWeeks).Should().NotContain("TwoWeeks");
    }

    // ---- 8 ----

    [Fact]
    public void Period_Custom_CarriesFromAndTo_AndOtherKindsDropTo()
    {
        var custom = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 9), false);
        var urls = new JusticeUrls(Shifts(custom), forDrawer: false);

        var self = Read(urls.Self());
        self["period"].Should().Be("custom");
        self["from"].Should().Be("2026-12-03");
        self["to"].Should().Be("2026-12-09");

        var week = Read(urls.Period(FairnessPeriodKind.Week));
        week["period"].Should().Be("week");
        week["from"].Should().Be("2026-12-03");
        week.Has("to").Should().BeFalse("to matters for a custom range only");

        Read(new JusticeUrls(Shifts(), forDrawer: false).Period(FairnessPeriodKind.Custom))["to"].Should().Be("2026-12-31", "a custom range starts from the range on screen");
    }

    // ---- 9 ----

    [Fact]
    public void Prev_And_Next_StepTheRangeAndKeepItsKind()
    {
        var month = new JusticeUrls(Shifts(), forDrawer: false);
        Read(month.Prev())["from"].Should().Be("2026-11-01");
        Read(month.Prev())["period"].Should().Be("month");
        Read(month.Next())["from"].Should().Be("2027-01-01");

        var week = new JusticeUrls(Shifts(PeriodOf(FairnessPeriodKind.TwoWeeks, 2026, 12, 6, 19)), forDrawer: false);
        Read(week.Prev())["from"].Should().Be("2026-11-22");
        Read(week.Next())["period"].Should().Be("2weeks");

        var custom = new JusticeUrls(Shifts(new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10), false)), forDrawer: false);
        var prev = Read(custom.Prev());
        prev["from"].Should().Be("2026-11-21");
        prev["to"].Should().Be("2026-11-30", "a custom range steps by its own length");
    }

    // ---- 10 ----

    [Fact]
    public void Prev_And_Next_AreNullWhenTheRangeWouldLeaveTheSupportedDates()
    {
        var start = new JusticeUrls(Shifts(new FairnessPeriod(FairnessPeriodKind.Week, DateOnly.MinValue, DateOnly.MinValue.AddDays(6), false)), forDrawer: false);
        var end = new JusticeUrls(Shifts(new FairnessPeriod(FairnessPeriodKind.Week, DateOnly.MaxValue.AddDays(-6), DateOnly.MaxValue, false)), forDrawer: false);

        start.Prev().Should().BeNull();
        start.Next().Should().NotBeNull();
        end.Next().Should().BeNull();
        end.Prev().Should().NotBeNull();
    }

    // ---- 11 ----

    [Fact]
    public void Rows_WritesItsToken_AndDropsTheDesk()
    {
        var urls = new JusticeUrls(Shifts(rows: FairnessRowsMode.People, desk: 9), forDrawer: false);

        var desks = Read(urls.Rows(FairnessRowsMode.Desks));
        desks["rows"].Should().Be("desks");
        desks.Has("desk").Should().BeFalse("the All desks link leaves the desk filter");

        var people = Read(urls.Rows(FairnessRowsMode.People));
        people["rows"].Should().Be("people", "the explicit token is always written");
        people.Has("desk").Should().BeFalse();
    }

    // ---- 12 ----

    [Fact]
    public void Drill_OnAShiftsDeskRow_GoesToThePeopleOfThatDesk()
    {
        var urls = new JusticeUrls(Shifts(rows: FairnessRowsMode.Desks, basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: false);

        var read = Read(urls.Drill(Desk(9)));

        read["rows"].Should().Be("people");
        read["desk"].Should().Be("9");
        read["tab"].Should().Be("shifts");
        read["mol"].Should().Be("5");
        read["jt"].Should().Be("7");
        read["basis"].Should().Be("equalshare");
        read["cmp"].Should().Be("prev");
        urls.Drill(FairnessTestData.PersonRow(1, "Dana", 1, 0, 1m)).Should().BeNull("person rows are never drillable");
    }

    // ---- 13 ----

    [Fact]
    public void Drill_OnChores_WalksOneLevelDownAndKeepsTheResolvedPath()
    {
        var top = new JusticeUrls(Chores(new ChoresPath(null, null, null)), forDrawer: false);
        Read(top.Drill(Group(FairnessRowKind.JobType, 3))).Query.Should().Contain(new KeyValuePair<string, string>("cjt", "3"));

        var atJobType = new JusticeUrls(Chores(new ChoresPath(3, null, null)), forDrawer: false);
        var molecule = Read(atJobType.Drill(Group(FairnessRowKind.Molecule, 8)));
        molecule["cjt"].Should().Be("3");
        molecule["cmol"].Should().Be("8");
        molecule.Has("cdesk").Should().BeFalse();

        var atMolecule = new JusticeUrls(Chores(new ChoresPath(3, 8, null)), forDrawer: false);
        var desk = Read(atMolecule.Drill(Group(FairnessRowKind.Desk, 11)));
        desk["cjt"].Should().Be("3");
        desk["cmol"].Should().Be("8");
        desk["cdesk"].Should().Be("11");

        // the resolved path wins over the raw request: the job-type level was auto-skipped into job type 3
        var skipped = new JusticeUrls(Chores(new ChoresPath(null, null, null)), forDrawer: false, breadcrumb: [Crumb(FairnessRowKind.JobType, null), Crumb(FairnessRowKind.JobType, 3, skipped: true)]);
        Read(skipped.Drill(Group(FairnessRowKind.Molecule, 8)))["cjt"].Should().Be("3");

        new JusticeUrls(OnCall(), forDrawer: false).Drill(Group(FairnessRowKind.Molecule, 8)).Should().BeNull("On-call has no drill");
    }

    // ---- 14 ----

    [Fact]
    public void Crumb_TruncatesThePathToThatLevel()
    {
        var all = Crumb(FairnessRowKind.JobType, null);
        var jobType = Crumb(FairnessRowKind.JobType, 3);
        var molecule = Crumb(FairnessRowKind.Molecule, 8);
        var desk = Crumb(FairnessRowKind.Desk, 11);
        var urls = new JusticeUrls(Chores(new ChoresPath(3, 8, 11)), forDrawer: false, breadcrumb: [all, jobType, molecule, desk]);

        var area = Read(urls.Crumb(all));
        area.Has("cjt").Should().BeFalse("the first crumb is the area level");
        area.Has("cmol").Should().BeFalse();
        area["tab"].Should().Be("chores");
        area["area"].Should().Be("2");

        var atJobType = Read(urls.Crumb(jobType));
        atJobType["cjt"].Should().Be("3");
        atJobType.Has("cmol").Should().BeFalse();

        var atMolecule = Read(urls.Crumb(molecule));
        atMolecule["cjt"].Should().Be("3");
        atMolecule["cmol"].Should().Be("8");
        atMolecule.Has("cdesk").Should().BeFalse();

        Read(urls.Crumb(desk))["cdesk"].Should().Be("11");
    }

    // ---- 15 ----

    [Fact]
    public void Basis_AlwaysWritesItsToken_AndTheDefaultIsWrittenOnlyWhenTheQueryCarriedIt()
    {
        var urls = new JusticeUrls(Shifts(), forDrawer: false);

        Read(urls.Basis(FairnessBasis.EqualShare))["basis"].Should().Be("equalshare");
        Read(urls.Basis(FairnessBasis.BySize))["basis"].Should().Be("bysize", "choosing a basis is explicit");
        Read(urls.Self()).Has("basis").Should().BeFalse("an untouched default stays out of the address");
        Read(new JusticeUrls(Shifts(), forDrawer: false, basisInQuery: true).Self())["basis"].Should().Be("bysize", "a basis that came in the query is not silently lost");
        new JusticeUrls(Shifts(), forDrawer: false, basisInQuery: true).BasisInQuery.Should().BeTrue();
        urls.BasisInQuery.Should().BeFalse();
    }

    // ---- 16 ----

    [Fact]
    public void Compare_WritesTokens_AndNullClearsIt()
    {
        var urls = new JusticeUrls(Shifts(compare: Nov), forDrawer: false);

        Read(urls.Compare(FairnessCompareKind.Previous))["cmp"].Should().Be("prev");
        Read(urls.Compare(FairnessCompareKind.MonthEarlier))["cmp"].Should().Be("month");
        Read(urls.Compare(null)).Has("cmp").Should().BeFalse();
        urls.Compare(FairnessCompareKind.MonthEarlier).Should().NotContain("MonthEarlier");

        var custom = new JusticeUrls(Shifts(compare: new FairnessCompare(FairnessCompareKind.Custom, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), false)), forDrawer: false);
        var read = Read(custom.Self());
        read["cmp"].Should().Be("custom");
        read["cmpFrom"].Should().Be("2026-09-01");
        read["cmpTo"].Should().Be("2026-09-30");
        Read(custom.Compare(null)).Has("cmpFrom").Should().BeFalse("clearing drops the custom dates too");
        Read(custom.Compare(FairnessCompareKind.Previous)).Has("cmpFrom").Should().BeFalse("a preset does not carry custom dates");
    }

    // ---- 17 ----

    [Fact]
    public void RoundTrip_EveryParameter_ComesBackAsTheStateThatWroteIt()
    {
        var shifts = new JusticeUrls(
            Shifts(new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 9), false), FairnessBasis.EqualShare, FairnessRowsMode.People, desk: 9,
                compare: new FairnessCompare(FairnessCompareKind.Custom, new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 9), false), jt: 7, fmol: 5),
            forDrawer: true, host: "shifts");
        var s = Read(shifts.Self());
        s.Query.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["handler"] = "Fragment", ["host"] = "shifts", ["fmol"] = "5", ["tab"] = "shifts", ["mol"] = "5", ["jt"] = "7", ["rows"] = "people", ["desk"] = "9",
            ["period"] = "custom", ["from"] = "2026-12-03", ["to"] = "2026-12-09", ["basis"] = "equalshare", ["cmp"] = "custom", ["cmpFrom"] = "2026-11-03", ["cmpTo"] = "2026-11-09",
        });

        var chores = Read(new JusticeUrls(Chores(new ChoresPath(0, 8, 11), FairnessBasis.EqualShare, Nov), forDrawer: false).Self());
        chores.Query.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["tab"] = "chores", ["area"] = "2", ["cjt"] = "0", ["cmol"] = "8", ["cdesk"] = "11", ["period"] = "month", ["from"] = "2026-12-01", ["basis"] = "equalshare", ["cmp"] = "prev",
        });

        var onCall = Read(new JusticeUrls(OnCall(), forDrawer: false).Self());
        onCall.Query.Should().BeEquivalentTo(new Dictionary<string, string> { ["tab"] = "oncall", ["area"] = "2", ["period"] = "month", ["from"] = "2026-12-01" });

        // every token parses back through FairnessTokens to the value that was written
        FairnessTokens.ParsePeriod(s["period"]).Should().Be(FairnessPeriodKind.Custom);
        FairnessTokens.ParseTab(chores["tab"]).Should().Be(FairnessTab.Chores);
        FairnessTokens.ParseBasis(s["basis"]).Should().Be(FairnessBasis.EqualShare);
        FairnessTokens.ParseRows(s["rows"]).Should().Be(FairnessRowsMode.People);
        FairnessTokens.ParseCompare(s["cmp"]).Should().Be(FairnessCompareKind.Custom);
    }

    // ---- 18 ----

    [Fact]
    public void BasisAndCompare_SurviveEveryLinkKind()
    {
        var all = Crumb(FairnessRowKind.JobType, null);
        var molecule = Crumb(FairnessRowKind.Molecule, 8);
        var cases = new (JusticeUrls Urls, Func<JusticeUrls, string?> Link)[]
        {
            (new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: false), u => u.Tab(FairnessTab.Chores)),
            (new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: false), u => u.Tab(FairnessTab.OnCall)),
            (new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: false), u => u.Period(FairnessPeriodKind.Week)),
            (new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: false), u => u.Prev()),
            (new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: false), u => u.Next()),
            (new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: false), u => u.Drill(Desk(3))),
            (new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: false), u => u.Rows(FairnessRowsMode.Desks)),
            (new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: true, host: "shifts"), u => u.FullView()),
            (new JusticeUrls(Shifts(basis: FairnessBasis.EqualShare, compare: Nov), forDrawer: false), u => u.Csv()),
            (new JusticeUrls(Chores(new ChoresPath(3, 8, null), FairnessBasis.EqualShare, Nov), forDrawer: false, breadcrumb: [all, molecule]), u => u.Crumb(all)),
            (new JusticeUrls(Chores(new ChoresPath(3, 8, null), FairnessBasis.EqualShare, Nov), forDrawer: false), u => u.Drill(Group(FairnessRowKind.Desk, 11))),
        };

        foreach (var (urls, link) in cases)
        {
            var read = Read(link(urls));
            read["basis"].Should().Be("equalshare");
            read["cmp"].Should().Be("prev");
        }
    }

    // ---- 19 ----

    [Fact]
    public void RowsAndDesk_AreKeptOnShiftsAndDroppedOnEveryOtherTab()
    {
        var shifts = new JusticeUrls(Shifts(rows: FairnessRowsMode.Desks), forDrawer: false);
        Read(shifts.Period(FairnessPeriodKind.Week))["rows"].Should().Be("desks");
        Read(shifts.Prev())["rows"].Should().Be("desks");
        Read(shifts.Basis(FairnessBasis.EqualShare))["rows"].Should().Be("desks");

        var people = new JusticeUrls(Shifts(rows: FairnessRowsMode.People, desk: 9), forDrawer: false);
        Read(people.Next())["desk"].Should().Be("9");

        foreach (var urls in new[] { new JusticeUrls(Chores(new ChoresPath(3, null, null)), forDrawer: false), new JusticeUrls(OnCall(), forDrawer: false) })
        {
            foreach (var link in new[] { urls.Self(), urls.Period(FairnessPeriodKind.Week), urls.Prev()!, urls.Basis(FairnessBasis.EqualShare), urls.FullView(), urls.Csv() })
            {
                var read = Read(link);
                read.Has("rows").Should().BeFalse();
                read.Has("desk").Should().BeFalse();
            }
        }

        Read(people.Tab(FairnessTab.Chores)).Has("desk").Should().BeFalse();
        Read(people.Tab(FairnessTab.OnCall)).Has("rows").Should().BeFalse();
    }

    // ---- 20 ----

    [Fact]
    public void CjtZero_NoJobType_SurvivesEveryLinkFromThatLevel()
    {
        var all = Crumb(FairnessRowKind.JobType, null);
        var noJobType = Crumb(FairnessRowKind.JobType, 0);
        var urls = new JusticeUrls(Chores(new ChoresPath(0, null, null), FairnessBasis.EqualShare, Nov), forDrawer: true, host: "chores", breadcrumb: [all, noJobType]);

        Read(urls.Self())["cjt"].Should().Be("0");
        Read(urls.Drill(Group(FairnessRowKind.Molecule, 8)))["cjt"].Should().Be("0", "cjt=0 is a real value, distinct from no cjt");
        Read(urls.Crumb(noJobType))["cjt"].Should().Be("0");
        Read(urls.Tab(FairnessTab.Chores))["cjt"].Should().Be("0", "choosing the tab you are on changes nothing");
        Read(urls.Period(FairnessPeriodKind.Week))["cjt"].Should().Be("0");
        Read(urls.Prev())["cjt"].Should().Be("0");
        Read(urls.Next())["cjt"].Should().Be("0");
        Read(urls.FullView())["cjt"].Should().Be("0");
        Read(urls.Csv())["cjt"].Should().Be("0");
        Read(urls.Basis(FairnessBasis.BySize))["cjt"].Should().Be("0");
        Read(urls.Crumb(all)).Has("cjt").Should().BeFalse("the area level has no cjt at all");
    }

    private static FairnessPeriod PeriodOf(FairnessPeriodKind kind, int year, int month, int fromDay, int toDay)
        => new(kind, new DateOnly(year, month, fromDay), new DateOnly(year, month, toDay), false);
}
