using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// The On-call tab (plan 4.7) and its where-to-focus list (plan 4.8). Scope is an AREA: one table per known duty type, each table
/// being the on-call pool of that type, counted in days. The pool rule is <see cref="OnCallPool"/>; the people are the active,
/// non-group users whose home desk is a counted desk of the area (no headquarters, no seeded test desk).
///
/// <para>Visibility (A5): a pool member is named only when <see cref="FairnessAccess.AllPeopleVisible"/> or their home molecule is
/// drillable. The members of any other molecule are folded into ONE locked row per molecule (raw days, no names) that still counts
/// in the average and the head count, so the viewer sees no name the On-call calendar would not show them.</para>
///
/// <para>Cost: a fixed number of SQL commands whatever the number of people or duty types (area, desks with their molecule, users,
/// duty types, last-assignment maximum, pool switches, duty counts).</para>
/// </summary>
internal sealed class OnCallFairnessBuilder : IFairnessBuilder
{
    private const int WhereToFocusTopN = 5;

    private readonly AppDbContext _db;
    private readonly TimeProvider _time;
    private readonly ICompanyLocalizationService? _names;
    private readonly ITenantResolver? _tenantResolver;

    public OnCallFairnessBuilder(AppDbContext db, TimeProvider time, ICompanyLocalizationService? names, ITenantResolver? tenantResolver)
    {
        _db = db;
        _time = time;
        _names = names;
        _tenantResolver = tenantResolver;
    }

    private sealed record AreaInfo(string Name, string? DisplayName);

    private sealed record DeskInfo(int Id, string Name, string? DisplayName, string? NameHe, int MoleculeId, string MoleculeName, string? MoleculeDisplayName);

    private sealed record PersonInfo(int Id, string DisplayName, int CompanyId, string? AvatarFileName);

    public async Task<FairnessView> BuildAsync(FairnessQuery query, FairnessAccess access, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(access);

        if (query.AreaId is not int areaId) return FairnessView.Empty(query);
        var area = await LoadAreaAsync(areaId, ct);
        if (area is null) return FairnessView.Empty(query);

        var desks = await LoadDesksAsync(areaId, ct);
        if (desks.Count == 0) return FairnessView.Empty(query);
        var people = await LoadPeopleAsync(desks, ct);
        if (people.Count == 0) return FairnessView.Empty(query);

        var types = await OnCallPool.KnownTypesAsync(_db, ct);
        var personIds = people.Select(p => p.Id).ToList();
        var states = await OnCallPool.GetStatesAsync(_db, personIds, types.Select(t => t.TypeValue).ToList(), ct);
        var days = await CountDaysAsync(personIds, query.Period, ct);

        var deskById = desks.ToDictionary(d => d.Id);
        var tables = new List<FairnessTable>(types.Count);
        foreach (var type in types)
            tables.Add(BuildTable(type, people, deskById, states, days, access));

        return new FairnessView(query, new FairnessName(null, OrgNames.Display(area.Name, area.DisplayName), null), tables, [], [], false);
    }

    public async Task<IReadOnlyList<FocusItem>> FocusAsync(FairnessQuery query, int? hostMoleculeId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);

        // The drawer helper ranks candidates of the caller's own active-desk molecule; a molecule outside the viewed area has none here.
        if (query.AreaId is not int areaId || hostMoleculeId is not int hostId) return [];
        // SECURITY-AUDITED: SAFE — Molecules has no tenant data of its own; this reads one molecule's area id to check that the host
        // molecule belongs to the area the viewer already opened (the page authorized it); nothing is returned from the row.
        var hostArea = await _db.Molecules.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.Id == hostId).Select(m => (int?)m.AreaId).FirstOrDefaultAsync(ct);
        if (hostArea != areaId) return [];

        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        var first = query.Period.From > today ? query.Period.From : today;
        var last = query.Period.To;
        if (first > last) return [];

        var types = await OnCallPool.KnownTypesAsync(_db, ct);
        var typeValues = types.Select(t => t.TypeValue).ToList();

        // A hole is a (date, type) pair with no uncancelled duty by a person of the area. "A person of the area" is the calendar's own
        // roster rule (OnCall.cshtml.cs): the home desk is any desk of any molecule of the area.
        // SECURITY-AUDITED: SAFE — OnDuties is a global table with no query filter; the Users and Companies subqueries are bounded by
        // the area id the viewer already opened, and only (date, type) pairs leave this query, never a person.
        var covered = (await (
                from d in _db.OnDuties.AsNoTracking()
                where d.CanceledAt == null && d.Date >= first && d.Date <= last && typeValues.Contains((int)d.Type)
                      && _db.Users.IgnoreQueryFilters().Any(u => u.Id == d.UserId
                          && _db.Companies.IgnoreQueryFilters().Any(c => c.Id == u.CompanyId
                              && _db.Molecules.IgnoreQueryFilters().Any(m => m.Id == c.MoleculeId && m.AreaId == areaId)))
                select new { d.Date, Type = (int)d.Type }
            ).ToListAsync(ct))
            .Select(x => (x.Date, x.Type))
            .ToHashSet();

        var items = new List<FocusItem>(WhereToFocusTopN);
        for (var date = first; date <= last; date = date.AddDays(1))
        {
            foreach (var type in types)
            {
                if (covered.Contains((date, type.TypeValue))) continue;
                items.Add(new FocusItem(
                    new UnfilledHole("onduty", null, date, EnglishLabel(date, type), 1, null, null, type.TypeValue, null),
                    type.Name,
                    hostMoleculeId));
                if (items.Count >= WhereToFocusTopN) return items;
            }
        }
        return items;
    }

    // ---- loading --------------------------------------------------------------------------------------------------

    private async Task<AreaInfo?> LoadAreaAsync(int areaId, CancellationToken ct)
    {
        // SECURITY-AUDITED: SAFE — Areas hold no tenant data; the area id is the one the page authorized (grant scope / On-call
        // calendar access) before building this tab.
        return await _db.Areas.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Id == areaId)
            .Select(a => new AreaInfo(a.Name, a.DisplayName))
            .FirstOrDefaultAsync(ct);
    }

    private async Task<List<DeskInfo>> LoadDesksAsync(int areaId, CancellationToken ct)
    {
        // SECURITY-AUDITED: SAFE — a desk is a tenant itself and a cross-company roster is the point of this tab; the read is
        // bounded by the authorized area id and returns only names and ids (the counted desks of the area and their molecule).
        var companies = _db.Companies.IgnoreQueryFilters();
        var molecules = _db.Molecules.IgnoreQueryFilters();
        var query =
            from c in JusticeScopeRules.DesksOfArea(companies, molecules, areaId)
            join m in molecules on c.MoleculeId equals (int?)m.Id
            select new { c.Id, c.Name, c.DisplayName, c.NameHe, MoleculeId = m.Id, MoleculeName = m.Name, MoleculeDisplayName = m.DisplayName };
        var rows = await query.AsNoTracking().ToListAsync(ct);
        return rows.Select(r => new DeskInfo(r.Id, r.Name, r.DisplayName, r.NameHe, r.MoleculeId, r.MoleculeName, r.MoleculeDisplayName)).ToList();
    }

    private async Task<List<PersonInfo>> LoadPeopleAsync(IReadOnlyList<DeskInfo> desks, CancellationToken ct)
    {
        var deskIds = desks.Select(d => d.Id).ToArray();
        // SECURITY-AUDITED: SAFE — a cross-company roster by design (the people of an area's desks), bounded by the counted desks of
        // the authorized area. Which names reach the output is decided afterwards by the A5 visibility rule in BuildTable.
        var rows = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.IsActive && u.AccountType != AccountType.GroupUser && deskIds.Contains(u.CompanyId))
            .Select(u => new { u.Id, u.DisplayName, u.CompanyId, u.AvatarFileName })
            .ToListAsync(ct);
        return rows.Select(u => new PersonInfo(u.Id, u.DisplayName, u.CompanyId, u.AvatarFileName)).ToList();
    }

    /// <summary>Done and planned days per (person, duty type) in the period; today (the local date) counts as done.</summary>
    private async Task<Dictionary<(int UserId, int Type), (int Done, int Planned)>> CountDaysAsync(
        IReadOnlyCollection<int> personIds, FairnessPeriod period, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        var ids = personIds.ToArray();
        var first = period.From;
        var last = period.To;
        // SECURITY-AUDITED: SAFE — OnDuties is a global table with no query filter; the read is bounded by an authorized roster
        // (the people of the area just loaded) and the period.
        var rows = await _db.OnDuties.AsNoTracking()
            .Where(d => d.CanceledAt == null && ids.Contains(d.UserId) && d.Date >= first && d.Date <= last)
            .Select(d => new { d.UserId, Type = (int)d.Type, d.Date })
            .ToListAsync(ct);

        var counts = new Dictionary<(int UserId, int Type), (int Done, int Planned)>();
        foreach (var row in rows)
        {
            counts.TryGetValue((row.UserId, row.Type), out var current);
            counts[(row.UserId, row.Type)] = row.Date <= today
                ? (current.Done + 1, current.Planned)
                : (current.Done, current.Planned + 1);
        }
        return counts;
    }

    // ---- one table ------------------------------------------------------------------------------------------------

    private static FairnessTable BuildTable(
        DutyTypeRef type,
        IReadOnlyList<PersonInfo> people,
        IReadOnlyDictionary<int, DeskInfo> deskById,
        IReadOnlyDictionary<(int UserId, int TypeValue), PoolState> states,
        IReadOnlyDictionary<(int UserId, int Type), (int Done, int Planned)> days,
        FairnessAccess access)
    {
        (int Done, int Planned) DaysOf(PersonInfo p) => days.GetValueOrDefault((p.Id, type.TypeValue));
        bool Visible(PersonInfo p) => access.AllPeopleVisible || access.DrillableMoleculeIds.Contains(deskById[p.CompanyId].MoleculeId);

        var members = people.Where(p => states[(p.Id, type.TypeValue)].InPool).ToList();
        var switchedOff = people.Where(p => states[(p.Id, type.TypeValue)].ExplicitOff).ToList();

        var pool = members.Count;
        var levelTotal = members.Sum(p => (decimal)(DaysOf(p).Done + DaysOf(p).Planned));
        var average = FairnessMath.Average(levelTotal, pool);
        var flagsEnabled = FairnessMath.FlagsEnabled(false, pool, pool);

        var rows = new List<FairnessRow>();
        foreach (var person in members.Where(Visible))
        {
            var (done, planned) = DaysOf(person);
            rows.Add(PersonRow(person, deskById[person.CompanyId], done, planned, average, flagsEnabled));
        }
        foreach (var molecule in members.Where(p => !Visible(p)).GroupBy(p => deskById[p.CompanyId].MoleculeId))
        {
            var info = deskById[molecule.First().CompanyId];
            var done = molecule.Sum(p => (decimal)DaysOf(p).Done);
            var planned = molecule.Sum(p => (decimal)DaysOf(p).Planned);
            rows.Add(LockedMoleculeRow(info, molecule.Count(), done, planned, average, flagsEnabled));
        }

        var notCounted = switchedOff.Where(Visible)
            .Select(p => NotCountedRow(p, deskById[p.CompanyId], DaysOf(p).Done, DaysOf(p).Planned))
            .ToList();
        var notCountedPeople = switchedOff.Count(p => !Visible(p));

        var orderedRows = Order(rows);
        var orderedNotCounted = Order(notCounted);
        return new FairnessTable(
            Id: "oncall-" + type.TypeValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Title: type.Name,
            Unit: FairnessUnit.Days,
            RowKind: FairnessRowKind.Person,
            BreakdownColumns: [],
            Rows: orderedRows,
            NotCounted: orderedNotCounted,
            NotCountedPeople: notCountedPeople,
            NotCountedCollapsed: true,
            LevelTotal: levelTotal,
            CountedPeople: pool,
            GroupsWithPeople: pool,
            Average: average,
            EqualShare: null,
            BasisApplies: false,
            Basis: FairnessBasis.BySize,
            FlagsEnabled: flagsEnabled,
            ScaleMax: FairnessMath.ScaleMax(orderedRows.Concat(orderedNotCounted)),
            Summary: FairnessMath.Summarize(orderedRows, pool, pool, levelTotal, false),
            Then: null);
    }

    /// <summary>Biggest total first, then by name in the page culture, then by DomId so equal names keep a stable order.</summary>
    private static List<FairnessRow> Order(IEnumerable<FairnessRow> rows)
        => rows.OrderByDescending(r => r.Total)
            .ThenBy(r => r.Name, StringComparer.CurrentCulture)
            .ThenBy(r => r.DomId, StringComparer.Ordinal)
            .ToList();

    private static FairnessRow PersonRow(PersonInfo person, DeskInfo desk, int done, int planned, decimal average, bool flagsEnabled)
    {
        var total = (decimal)(done + planned);
        return new FairnessRow(
            DomId: "p" + person.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ExportKey: null,
            Id: person.Id,
            Kind: FairnessRowKind.Person,
            Name: person.DisplayName,
            Tag: DeskTag(desk),
            Done: done,
            Planned: planned,
            People: 1,
            ItemCount: null,
            Expected: average,
            Difference: total - average,
            DifferencePercent: FairnessMath.Percent(total, average),
            Flag: FairnessMath.Flag(total, average, FairnessUnit.Days, flagsEnabled),
            Breakdown: [],
            Details: [],
            IsDrillable: false,
            IsLocked: false,
            AvatarUrl: JusticeAvatar.ThumbUrl(person.AvatarFileName, person.CompanyId, person.Id),
            Then: null);
    }

    /// <summary>One molecule's pool members, folded: raw days, expecting People times the average, no names, no avatar.</summary>
    private static FairnessRow LockedMoleculeRow(DeskInfo desk, int people, decimal done, decimal planned, decimal average, bool flagsEnabled)
    {
        var total = done + planned;
        var expected = people * average;
        return new FairnessRow(
            DomId: "m" + desk.MoleculeId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ExportKey: desk.MoleculeName,
            Id: desk.MoleculeId,
            Kind: FairnessRowKind.Molecule,
            Name: OrgNames.Display(desk.MoleculeName, desk.MoleculeDisplayName),
            Tag: null,
            Done: done,
            Planned: planned,
            People: people,
            ItemCount: null,
            Expected: expected,
            Difference: total - expected,
            DifferencePercent: FairnessMath.Percent(total, expected),
            Flag: FairnessMath.GroupFlag(total, expected, FairnessUnit.Days, flagsEnabled, people),
            Breakdown: [],
            Details: [],
            IsDrillable: false,
            IsLocked: true,
            AvatarUrl: null,
            Then: null);
    }

    /// <summary>A switched-off person: the real counts, compared with nothing (expected 0, no difference, no tag).</summary>
    private static FairnessRow NotCountedRow(PersonInfo person, DeskInfo desk, int done, int planned)
        => PersonRow(person, desk, done, planned, 0m, flagsEnabled: false) with { Difference = 0m, DifferencePercent = null };

    private static FairnessName DeskTag(DeskInfo desk)
        => new(null, OrgNames.Display(desk.Name, desk.DisplayName), string.IsNullOrWhiteSpace(desk.NameHe) ? null : desk.NameHe);

    private static string EnglishLabel(DateOnly date, DutyTypeRef type)
    {
        var name = type.Name.ResourceKey ?? type.Name.Text ?? type.Name.TextHe ?? "";
        return $"{date.ToString("ddd MMM d", System.Globalization.CultureInfo.InvariantCulture)} — {name}";
    }
}
