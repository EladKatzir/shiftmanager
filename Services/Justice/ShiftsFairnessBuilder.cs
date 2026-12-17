using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// The Shifts tab of the Justice redesign (plan 4.7 Shifts, 4.8). One molecule, one job type, one period: People mode (one row per
/// person), the <c>DeskId</c> drill (one desk's people, measured against the whole molecule) and Desks mode (one row per desk).
/// <para>The pool is the molecule's active, non-group, shift-doing people of the viewed job type (any job type on a Tech molecule),
/// whose HOME desk is a counted desk of the molecule (no headquarters, no seeded test desk). Their assignments are read wherever the
/// instance sits (PD-1: <c>ShiftInstance.CompanyId</c> is provenance, never a filter), restricted to the shift types of the
/// molecule's calendar (<see cref="ShiftCalendarQueries.AssignmentsForCalendar"/>), minus the exempt keys. "Done" is a work date up
/// to and including the server's LOCAL today (PD-7).</para>
/// <para>The builder is compare-agnostic (the façade builds twice and merges), reads with a handful of constant-size queries, and
/// never gates <c>DeskId</c> itself (the page does). User-visible names leave as data; the partials localize them.</para>
/// </summary>
internal sealed class ShiftsFairnessBuilder : IFairnessBuilder
{
    /// <summary>"Where to focus" lists at most this many items (the old <c>WhereToFocusTopN</c>).</summary>
    private const int FocusTopN = 5;

    private static readonly ShiftBucket[] Buckets = Enum.GetValues<ShiftBucket>();
    private static readonly IReadOnlyList<ShiftBucket> BucketColumns = Array.AsReadOnly(Buckets);

    private readonly AppDbContext _db;
    private readonly TimeProvider _time;
    private readonly ICompanyLocalizationService? _names;
    private readonly ITenantResolver? _tenantResolver;

    public ShiftsFairnessBuilder(AppDbContext db, TimeProvider time, ICompanyLocalizationService? names, ITenantResolver? tenantResolver)
    {
        _db = db;
        _time = time;
        _names = names;
        _tenantResolver = tenantResolver;
    }

    /// <summary>PD-7: "today" is the server's LOCAL date, never the UTC date.</summary>
    private DateOnly Today() => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

    // ---------------------------------------------------------------- build

    public async Task<FairnessView> BuildAsync(FairnessQuery query, FairnessAccess access, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(access);

        if (query.MoleculeId is not int moleculeId) return FairnessView.Empty(query);

        // Molecule has no tenant query filter, so no IgnoreQueryFilters is needed (or wanted) here.
        var molecule = await _db.Molecules.AsNoTracking().FirstOrDefaultAsync(m => m.Id == moleculeId, ct);
        if (molecule is null) return FairnessView.Empty(query);

        var isTech = molecule.Type == MoleculeType.Tech;
        int? jobTypeId = isTech ? null : query.JobTypeId;    // a Tech molecule has no job-type split

        // Company has no tenant query filter. The counted desks of the molecule: no headquarters, no seeded test desk.
        var desks = JusticeScopeRules.DesksOfMolecule(_db.Companies, moleculeId);
        var deskRows = await desks.AsNoTracking()
            .Select(c => new DeskInfo(c.Id, c.Name, c.DisplayName, c.NameHe))
            .ToListAsync(ct);

        // SECURITY-AUDITED: SAFE — the pool spans every counted desk of ONE molecule the caller already gated (the page checks the
        // viewer's Justice scope before it builds this view); the roster rule is the shared calendar roster, narrowed to people who
        // do shifts; only ids, names and the avatar file leave this query.
        var pool = await ShiftCalendarQueries.UsersForCalendar(_db.Users.IgnoreQueryFilters(), desks, moleculeId, jobTypeId)
            .Where(u => u.DoesShifts)
            .AsNoTracking()
            .Select(u => new PoolPerson(u.Id, u.DisplayName, u.CompanyId, u.AvatarFileName))
            .ToListAsync(ct);

        var usage = await LoadUsageAsync(pool, moleculeId, jobTypeId, query.Period, ct);
        var persons = BuildPersons(pool, usage);
        var deskById = deskRows.ToDictionary(d => d.Id);

        var table = query.Rows == FairnessRowsMode.Desks
            ? BuildDesksTable(query, access, deskRows, persons, usage.Types)
            : BuildPeopleTable(query, deskById, persons);

        var options = isTech
            ? new List<FairnessOption>()
            : await JobTypeOptionsAsync(molecule, ct);

        return new FairnessView(
            query,
            new FairnessName(null, OrgNames.Display(molecule.Name, molecule.DisplayName), null),
            [table],
            [],
            options,
            isTech);
    }

    // ---------------------------------------------------------------- the pool's shifts

    /// <summary>One person's shifts of the period, split per shift type.</summary>
    private sealed class Usage
    {
        public Dictionary<int, (int Done, int Planned)> ByType { get; } = new();
    }

    private sealed record LoadedUsage(Dictionary<int, Usage> ByUser, Dictionary<int, TypeInfo> Types);

    private async Task<LoadedUsage> LoadUsageAsync(
        IReadOnlyList<PoolPerson> pool, int moleculeId, int? jobTypeId, FairnessPeriod period, CancellationToken ct)
    {
        var byUser = new Dictionary<int, Usage>();
        var types = new Dictionary<int, TypeInfo>();
        if (pool.Count == 0) return new LoadedUsage(byUser, types);

        var from = period.From;
        var to = period.To;
        var today = Today();
        var poolIds = pool.Select(p => p.Id).ToList();

        // SECURITY-AUDITED: SAFE — PersonShiftQueries.AssignmentsOfUsers is bounded by the pool's own ids (people of one gated
        // molecule); the assignments are read wherever their instance sits (PD-1: provenance is not a filter), then cut to the
        // molecule's own shift types and the period.
        var rows = await ShiftCalendarQueries.AssignmentsForCalendar(PersonShiftQueries.AssignmentsOfUsers(_db, poolIds), moleculeId, jobTypeId)
            .Where(sa => sa.ShiftInstance.WorkDate >= from && sa.ShiftInstance.WorkDate <= to
                && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_HOME
                && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_HOME_AM
                && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_HOME_PM
                && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_OFFLINE)
            .AsNoTracking()
            .Select(sa => new { UserId = sa.UserId!.Value, sa.ShiftInstance.ShiftTypeId, sa.ShiftInstance.WorkDate })
            .ToListAsync(ct);
        if (rows.Count == 0) return new LoadedUsage(byUser, types);

        var typeIds = rows.Select(r => r.ShiftTypeId).Distinct().ToList();
        // ShiftType has no tenant query filter.
        var loaded = await _db.ShiftTypes.AsNoTracking().Where(st => typeIds.Contains(st.Id)).ToListAsync(ct);
        var names = await ResolveNamesAsync(loaded, ct);
        foreach (var type in loaded)
            types[type.Id] = new TypeInfo(type.Id, names[type.Id], ShiftBuckets.Bucket(type.Start, type.End), type.JobTypeId);

        foreach (var row in rows)
        {
            if (!byUser.TryGetValue(row.UserId, out var usage)) byUser[row.UserId] = usage = new Usage();
            var (done, planned) = usage.ByType.GetValueOrDefault(row.ShiftTypeId);
            usage.ByType[row.ShiftTypeId] = row.WorkDate <= today ? (done + 1, planned) : (done, planned + 1);
        }
        return new LoadedUsage(byUser, types);
    }

    /// <summary>
    /// Shift type id to its name: the company-aware resolver for the VIEWED desk when the localization stack is present (one call
    /// per distinct type), else the Hebrew name under a Hebrew UI culture, else the computed name.
    /// </summary>
    private async Task<Dictionary<int, string>> ResolveNamesAsync(IReadOnlyCollection<ShiftType> types, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_names is not null && _tenantResolver is not null)
            return await ShiftTypeNames.ResolveAsync(_names, types, _tenantResolver.GetCurrentTenantId(), CultureInfo.CurrentUICulture.Name);

        var hebrew = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("he", StringComparison.OrdinalIgnoreCase);
        return types.ToDictionary(t => t.Id, t => hebrew && !string.IsNullOrWhiteSpace(t.NameHe) ? t.NameHe! : t.Name);
    }

    // ---------------------------------------------------------------- persons

    private sealed record DeskInfo(int Id, string Name, string? DisplayName, string? NameHe);

    private sealed record PoolPerson(int Id, string DisplayName, int DeskId, string? AvatarFileName);

    private sealed record TypeInfo(int Id, string Name, ShiftBucket Bucket, int? JobTypeId);

    /// <summary>A pool member with their figures.</summary>
    private sealed class Person
    {
        public required PoolPerson Pool { get; init; }
        public int Done { get; init; }
        public int Planned { get; init; }
        public int Total => Done + Planned;
        public required int[] BucketDone { get; init; }
        public required int[] BucketPlanned { get; init; }
        public required List<FairnessDetail> Details { get; init; }
        /// <summary>Shift type id to (done, planned): what a desk row merges, by type and never by display name.</summary>
        public required IReadOnlyDictionary<int, (int Done, int Planned)> Counts { get; init; }
    }

    private static readonly IReadOnlyDictionary<int, (int Done, int Planned)> NoCounts = new Dictionary<int, (int Done, int Planned)>();

    private static List<Person> BuildPersons(IReadOnlyList<PoolPerson> pool, LoadedUsage usage)
    {
        var persons = new List<Person>(pool.Count);
        foreach (var member in pool)
        {
            var bucketDone = new int[Buckets.Length];
            var bucketPlanned = new int[Buckets.Length];
            var done = 0;
            var planned = 0;
            IReadOnlyDictionary<int, (int Done, int Planned)> byType = NoCounts;
            if (usage.ByUser.TryGetValue(member.Id, out var own))
            {
                byType = own.ByType;
                foreach (var (typeId, counts) in own.ByType)
                {
                    var type = usage.Types[typeId];
                    bucketDone[(int)type.Bucket] += counts.Done;
                    bucketPlanned[(int)type.Bucket] += counts.Planned;
                    done += counts.Done;
                    planned += counts.Planned;
                }
            }
            persons.Add(new Person
            {
                Pool = member, Done = done, Planned = planned, BucketDone = bucketDone, BucketPlanned = bucketPlanned,
                Details = DetailsOf(byType, usage.Types), Counts = byType,
            });
        }
        return persons;
    }

    /// <summary>Details ordered by bucket, then name, then type id (so two types of one name keep a fixed order).</summary>
    private static List<FairnessDetail> DetailsOf(
        IEnumerable<KeyValuePair<int, (int Done, int Planned)>> counts, IReadOnlyDictionary<int, TypeInfo> types)
        => counts.Select(kv => (Type: types[kv.Key], kv.Value.Done, kv.Value.Planned))
            .OrderBy(x => x.Type.Bucket)
            .ThenBy(x => x.Type.Name, StringComparer.Ordinal)
            .ThenBy(x => x.Type.Id)
            .Select(x => new FairnessDetail(x.Type.Bucket, x.Type.Name, x.Done, x.Planned))
            .ToList();

    private static string PersonName(PoolPerson person)
        => string.IsNullOrWhiteSpace(person.DisplayName) ? $"#{person.Id}" : person.DisplayName;

    private static int CompareByTotalThenName(int totalA, string nameA, int idA, int totalB, string nameB, int idB)
    {
        var byTotal = totalB.CompareTo(totalA);
        if (byTotal != 0) return byTotal;
        var byName = string.Compare(nameA, nameB, StringComparison.Ordinal);
        return byName != 0 ? byName : idA.CompareTo(idB);
    }

    // ---------------------------------------------------------------- People mode

    private static FairnessTable BuildPeopleTable(FairnessQuery query, Dictionary<int, DeskInfo> deskById, List<Person> persons)
    {
        var n = persons.Count;
        var levelTotal = (decimal)persons.Sum(p => p.Total);
        var average = FairnessMath.Average(levelTotal, n);
        var flagsEnabled = FairnessMath.FlagsEnabled(false, n, n);
        var bucketTotals = Buckets.Select(b => persons.Sum(p => p.BucketDone[(int)b] + p.BucketPlanned[(int)b])).ToArray();

        // The DeskId drill (R10): only that desk's people are listed, but every figure of the table is the whole pool's.
        var shown = query.DeskId is int deskId ? persons.Where(p => p.Pool.DeskId == deskId).ToList() : persons;
        shown = shown.OrderBy(p => p, Comparer<Person>.Create((a, b) =>
            CompareByTotalThenName(a.Total, PersonName(a.Pool), a.Pool.Id, b.Total, PersonName(b.Pool), b.Pool.Id))).ToList();

        var rows = new List<FairnessRow>(shown.Count);
        foreach (var person in shown)
        {
            var total = (decimal)person.Total;
            var cells = Buckets.Select(b => FairnessMath.PersonCell(
                b, person.BucketDone[(int)b], person.BucketPlanned[(int)b], bucketTotals[(int)b], n, flagsEnabled)).ToList();
            deskById.TryGetValue(person.Pool.DeskId, out var desk);
            rows.Add(new FairnessRow(
                DomId: $"p{person.Pool.Id}",
                ExportKey: null,
                Id: person.Pool.Id,
                Kind: FairnessRowKind.Person,
                Name: PersonName(person.Pool),
                Tag: desk is null ? null : new FairnessName(null, OrgNames.Display(desk.Name, desk.DisplayName), desk.NameHe),
                Done: person.Done,
                Planned: person.Planned,
                People: 1,
                ItemCount: null,
                Expected: average,
                Difference: total - average,
                DifferencePercent: FairnessMath.Percent(total, average),
                Flag: FairnessMath.Flag(total, average, FairnessUnit.Shifts, flagsEnabled),
                Breakdown: cells,
                Details: person.Details,
                IsDrillable: false,
                IsLocked: false,
                AvatarUrl: JusticeAvatar.ThumbUrl(person.Pool.AvatarFileName, person.Pool.DeskId, person.Pool.Id),
                Then: null));
        }

        var title = query.DeskId is int drilled && deskById.TryGetValue(drilled, out var drilledDesk)
            ? new FairnessName(null, OrgNames.Display(drilledDesk.Name, drilledDesk.DisplayName), drilledDesk.NameHe)
            : new FairnessName("Justice_Tab_Shifts", "Shifts", null);

        return new FairnessTable(
            Id: "shifts-people",
            Title: title,
            Unit: FairnessUnit.Shifts,
            RowKind: FairnessRowKind.Person,
            BreakdownColumns: BucketColumns,
            Rows: rows,
            NotCounted: [],
            NotCountedPeople: 0,
            NotCountedCollapsed: false,
            LevelTotal: levelTotal,
            CountedPeople: n,
            GroupsWithPeople: n,
            Average: average,
            EqualShare: null,
            BasisApplies: false,
            Basis: FairnessBasis.BySize,
            FlagsEnabled: flagsEnabled,
            ScaleMax: FairnessMath.ScaleMax(rows),
            Summary: FairnessMath.Summarize(rows, n, n, levelTotal, isGroupTable: false),
            Then: null);
    }

    // ---------------------------------------------------------------- Desks mode

    private static FairnessTable BuildDesksTable(
        FairnessQuery query, FairnessAccess access, List<DeskInfo> deskRows, List<Person> persons, IReadOnlyDictionary<int, TypeInfo> types)
    {
        var n = persons.Count;
        var byDesk = persons.GroupBy(p => p.Pool.DeskId).ToDictionary(g => g.Key, g => g.ToList());
        var levelTotal = (decimal)persons.Sum(p => p.Total);
        var groups = deskRows.Count(d => byDesk.ContainsKey(d.Id));
        var flagsEnabled = FairnessMath.FlagsEnabled(true, n, groups);
        var bucketTotals = Buckets.Select(b => persons.Sum(p => p.BucketDone[(int)b] + p.BucketPlanned[(int)b])).ToArray();

        var rows = new List<FairnessRow>(deskRows.Count);
        foreach (var desk in deskRows)
        {
            var members = byDesk.GetValueOrDefault(desk.Id) ?? [];
            var people = members.Count;
            var done = (decimal)members.Sum(p => p.Done);
            var planned = (decimal)members.Sum(p => p.Planned);
            var total = done + planned;
            var expected = FairnessMath.Expected(query.Basis, levelTotal, n, groups, people);
            var drillable = people > 0 && access.DrillableCompanyIds.Contains(desk.Id);
            var name = OrgNames.Desk(desk.Name, desk.DisplayName, desk.NameHe);

            var cells = Buckets.Select(b => FairnessMath.GroupCell(
                b, members.Sum(p => p.BucketDone[(int)b]), members.Sum(p => p.BucketPlanned[(int)b]),
                query.Basis, bucketTotals[(int)b], n, groups, people, flagsEnabled)).ToList();

            rows.Add(new FairnessRow(
                DomId: $"d{desk.Id}",
                ExportKey: desk.Name,
                Id: desk.Id,
                Kind: FairnessRowKind.Desk,
                Name: name,
                Tag: null,
                Done: done,
                Planned: planned,
                People: people,
                ItemCount: null,
                Expected: expected,
                Difference: total - expected,
                DifferencePercent: FairnessMath.Percent(total, expected),
                Flag: FairnessMath.GroupFlag(total, expected, FairnessUnit.Shifts, flagsEnabled, people),
                Breakdown: cells,
                Details: DeskDetails(members, types),
                IsDrillable: drillable,
                IsLocked: people > 0 && !drillable,
                AvatarUrl: null,
                Then: null));
        }

        rows.Sort((a, b) => CompareByTotalThenName((int)a.Total, a.Name, a.Id, (int)b.Total, b.Name, b.Id));

        return new FairnessTable(
            Id: "shifts-desks",
            Title: new FairnessName("Justice_Level_Desks", "Desks", null),
            Unit: FairnessUnit.Shifts,
            RowKind: FairnessRowKind.Desk,
            BreakdownColumns: BucketColumns,
            Rows: rows,
            NotCounted: [],
            NotCountedPeople: 0,
            NotCountedCollapsed: false,
            LevelTotal: levelTotal,
            CountedPeople: n,
            GroupsWithPeople: groups,
            Average: FairnessMath.Average(levelTotal, n),
            EqualShare: groups > 0 ? levelTotal / groups : 0m,
            BasisApplies: true,
            Basis: query.Basis,
            FlagsEnabled: flagsEnabled,
            ScaleMax: FairnessMath.ScaleMax(rows),
            Summary: FairnessMath.Summarize(rows, n, groups, levelTotal, isGroupTable: true),
            Then: null);
    }

    /// <summary>
    /// A desk's details: the same shape as a person's, one entry per shift TYPE (plan 4.7 step 7b), summed over the desk's people.
    /// Merged by type id, never by display name: two types that share a name stay two details.
    /// </summary>
    private static List<FairnessDetail> DeskDetails(List<Person> members, IReadOnlyDictionary<int, TypeInfo> types)
    {
        var merged = new Dictionary<int, (int Done, int Planned)>();
        foreach (var (typeId, counts) in members.SelectMany(m => m.Counts))
        {
            var (done, planned) = merged.GetValueOrDefault(typeId);
            merged[typeId] = (done + counts.Done, planned + counts.Planned);
        }
        return DetailsOf(merged, types);
    }

    // ---------------------------------------------------------------- job-type options

    private async Task<List<FairnessOption>> JobTypeOptionsAsync(Molecule molecule, CancellationToken ct)
    {
        // SECURITY-AUDITED: SAFE — JobType is area configuration, not tenant data; the predicate is bounded by the molecule's own
        // area and molecule (the same rule as JobTypeService.GetJobTypesForMoleculeAsync, which reads it with filters ignored too).
        var rows = await JobTypeService.JobTypesOfMolecule(_db.JobTypes.IgnoreQueryFilters(), molecule)
            .OrderBy(jt => jt.SortOrder)
            .ThenBy(jt => jt.Name)
            .AsNoTracking()
            .Select(jt => new { jt.Id, jt.Name, jt.DisplayName })
            .ToListAsync(ct);
        return rows.Select(jt => new FairnessOption(jt.Id, OrgNames.Display(jt.Name, jt.DisplayName))).ToList();
    }

    // ---------------------------------------------------------------- where to focus

    public async Task<IReadOnlyList<FocusItem>> FocusAsync(FairnessQuery query, int? hostMoleculeId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);

        // The host tab's molecule wins: the items echo it, so the holes must be the ones of that same molecule.
        var scope = hostMoleculeId ?? query.MoleculeId;
        if (scope is not int moleculeId) return [];

        var molecule = await _db.Molecules.AsNoTracking().FirstOrDefaultAsync(m => m.Id == moleculeId, ct);
        if (molecule is null) return [];

        int? jobTypeId = molecule.Type == MoleculeType.Tech ? null : query.JobTypeId;
        var from = Today() > query.Period.From ? Today() : query.Period.From;
        var to = query.Period.To;
        if (from > to) return [];

        // The shift types of this molecule's calendar (an area-scoped overlay type has no molecule and is out, as in the counts),
        // minus the exempt keys.
        var typeIds = await ShiftCalendarQueries.ShiftTypesForCalendar(_db.ShiftTypes, moleculeId, molecule.AreaId, jobTypeId)
            .Where(st => st.MoleculeId == moleculeId
                && st.Key != ShiftType.KEY_HOME && st.Key != ShiftType.KEY_HOME_AM
                && st.Key != ShiftType.KEY_HOME_PM && st.Key != ShiftType.KEY_OFFLINE)
            .Select(st => st.Id)
            .ToListAsync(ct);
        if (typeIds.Count == 0) return [];

        // Any counted desk of the molecule, so the eligibility handler's molecule check never forbids a listed hole.
        var deskIds = await JusticeScopeRules.DesksOfMolecule(_db.Companies, moleculeId).Select(c => c.Id).ToListAsync(ct);
        if (deskIds.Count == 0) return [];

        // SECURITY-AUDITED: SAFE — cross-desk by design (a hole on any desk of the molecule); bounded to the molecule's own shift
        // types and counted desks, which the caller gated at the page boundary.
        var holes = await _db.ShiftInstances.IgnoreQueryFilters()
            .Where(si => typeIds.Contains(si.ShiftTypeId) && deskIds.Contains(si.CompanyId)
                && si.WorkDate >= from && si.WorkDate <= to)
            .Select(si => new
            {
                si.Id,
                si.CompanyId,
                si.WorkDate,
                si.ShiftTypeId,
                si.StaffingRequired,
                Filled = _db.ShiftAssignments.IgnoreQueryFilters().Count(a => a.ShiftInstanceId == si.Id && a.UserId != null),
            })
            .Where(x => x.StaffingRequired > x.Filled)
            .OrderBy(x => x.WorkDate)
            .ThenByDescending(x => x.StaffingRequired - x.Filled)
            .ThenBy(x => x.Id)
            .Take(FocusTopN)
            .ToListAsync(ct);
        if (holes.Count == 0) return [];

        var holeTypeIds = holes.Select(h => h.ShiftTypeId).Distinct().ToList();
        var types = await _db.ShiftTypes.AsNoTracking().Where(st => holeTypeIds.Contains(st.Id)).ToListAsync(ct);
        var names = await ResolveNamesAsync(types, ct);
        var jobTypes = types.ToDictionary(t => t.Id, t => t.JobTypeId);

        return holes.Select(h => new FocusItem(
            new UnfilledHole(
                Kind: "shift",
                ShiftInstanceId: h.Id,
                Date: h.WorkDate,
                Label: $"{h.WorkDate:ddd MMM d} — {names[h.ShiftTypeId]}",
                Deficit: h.StaffingRequired - h.Filled,
                CompanyId: h.CompanyId,
                JobTypeId: jobTypes[h.ShiftTypeId],
                DutyTypeValue: null,
                UserId: null),
            new FairnessName(null, names[h.ShiftTypeId], null),
            hostMoleculeId)).ToList();
    }
}
