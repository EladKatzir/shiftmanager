using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// The Chores tab of the Justice redesign (plan 4.7 Chores, 4.8). One area, one period and a drill path
/// (job types, then molecules, then desks, then people); each level is one table. The figures are chore MINUTES.
/// <para>Who counts: every active, non-group person whose HOME desk is a counted desk of the area (no headquarters, no seeded test
/// desk). A person who does chores (<c>DoesChores</c>) is a doer and is counted; a person who does not is greyed and is in no
/// average and no group headcount, whatever chores they hold. Chores count when they are not canceled, fall in the period and
/// belong to a molecule of the area (<see cref="ShiftCalendarQueries.ChoresOfMolecules"/>: stamped for it, or a legacy chore of no
/// molecule whose own desk belongs to it). A waiver blocks one chore type; it never removes the person. "Done" is a date up to and
/// including the server's LOCAL today (PD-7).</para>
/// <para>The whole area is read with six constant-size queries; every level, the start path, the single-child skip and where-to-focus
/// are computed in memory from that one read. The builder is compare-agnostic (the façade builds twice and merges), and it never
/// localizes: names leave as data.</para>
/// </summary>
internal sealed class ChoresFairnessBuilder : IFairnessBuilder
{
    /// <summary>"Where to focus" lists at most this many items (the old <c>WhereToFocusTopN</c>).</summary>
    private const int FocusTopN = 5;

    /// <summary>The year-long guard of the next-free-date search (periods are capped at 92 days, so this never binds).</summary>
    private const int MaxFreeDateSearchDays = 400;

    private static readonly IReadOnlyList<ShiftBucket> NoColumns = [];

    private readonly AppDbContext _db;
    private readonly TimeProvider _time;
    private readonly ICompanyLocalizationService? _names;
    private readonly ITenantResolver? _tenantResolver;

    public ChoresFairnessBuilder(AppDbContext db, TimeProvider time, ICompanyLocalizationService? names, ITenantResolver? tenantResolver)
    {
        _db = db;
        _time = time;
        _names = names;
        _tenantResolver = tenantResolver;
    }

    /// <summary>PD-7: "today" is the server's LOCAL date, never the UTC date.</summary>
    private DateOnly Today() => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

    // ---------------------------------------------------------------- the area, read once

    private sealed record MoleculeInfo(int Id, string Name, string DisplayName);

    private sealed record DeskInfo(int Id, int MoleculeId, string Name, string? DisplayName, string? NameHe);

    private sealed record JobTypeInfo(int Id, string Name, string DisplayName, int SortOrder);

    private sealed record UserRow(int Id, string DisplayName, int CompanyId, int? JobTypeId, bool DoesChores, string? AvatarFileName);

    /// <summary>One person of the area with their chore figures of the period.</summary>
    private sealed class PersonInfo
    {
        public required int Id { get; init; }
        public required string DisplayName { get; init; }
        public required int DeskId { get; init; }
        public required int MoleculeId { get; init; }
        /// <summary>The job type id; 0 = no job type.</summary>
        public required int JobTypeKey { get; init; }
        public required bool Doer { get; init; }
        public string? AvatarFileName { get; init; }
        public decimal Done { get; set; }
        public decimal Planned { get; set; }
        public int ItemCount { get; set; }
        public HashSet<DateOnly> Dates { get; } = new();
        public decimal Total => Done + Planned;
        public string Name => string.IsNullOrWhiteSpace(DisplayName) ? $"#{Id}" : DisplayName;
    }

    private sealed record AreaData(
        Area Area,
        IReadOnlyList<MoleculeInfo> Molecules,
        IReadOnlyList<DeskInfo> Desks,
        IReadOnlyList<PersonInfo> People,
        IReadOnlyDictionary<int, JobTypeInfo> JobTypes);

    private async Task<AreaData?> LoadAsync(int areaId, FairnessPeriod period, CancellationToken ct)
    {
        // Area, Molecule, Company and JobType carry no tenant query filter.
        var area = await _db.Areas.AsNoTracking().FirstOrDefaultAsync(a => a.Id == areaId, ct);
        if (area is null) return null;

        var molecules = await _db.Molecules.AsNoTracking().Where(m => m.AreaId == areaId)
            .Select(m => new MoleculeInfo(m.Id, m.Name, m.DisplayName)).ToListAsync(ct);
        var moleculeIds = molecules.Select(m => m.Id).ToList();

        var desks = moleculeIds.Count == 0
            ? new List<DeskInfo>()
            : await JusticeScopeRules.DesksOfMolecules(_db.Companies, moleculeIds).AsNoTracking()
                .Select(c => new DeskInfo(c.Id, c.MoleculeId!.Value, c.Name, c.DisplayName, c.NameHe)).ToListAsync(ct);
        var deskById = desks.ToDictionary(d => d.Id);
        var deskIds = desks.Select(d => d.Id).ToList();

        // SECURITY-AUDITED: SAFE — the people of ONE area's counted desks, which the caller gated at the page boundary; only ids,
        // names, the job type, the chore flag and the avatar file are read.
        var rawPeople = new List<UserRow>();
        if (deskIds.Count > 0)
        {
            rawPeople = await _db.Users.IgnoreQueryFilters()
                .Where(u => u.IsActive && u.AccountType != AccountType.GroupUser && deskIds.Contains(u.CompanyId))
                .AsNoTracking()
                .Select(u => new UserRow(u.Id, u.DisplayName, u.CompanyId, u.JobTypeId, u.DoesChores, u.AvatarFileName))
                .ToListAsync(ct);
        }

        // SECURITY-AUDITED: SAFE — JobType is area configuration, not tenant data; bounded to the one area (names only).
        var jobTypes = await _db.JobTypes.IgnoreQueryFilters().AsNoTracking().Where(j => j.AreaId == areaId)
            .Select(j => new JobTypeInfo(j.Id, j.Name, j.DisplayName, j.SortOrder)).ToListAsync(ct);

        var people = rawPeople.Select(u => new PersonInfo
        {
            Id = u.Id,
            DisplayName = u.DisplayName,
            DeskId = u.CompanyId,
            MoleculeId = deskById[u.CompanyId].MoleculeId,
            JobTypeKey = u.JobTypeId ?? 0,
            Doer = u.DoesChores,
            AvatarFileName = u.AvatarFileName,
        }).ToList();

        if (people.Count > 0)
        {
            var from = period.From;
            var to = period.To;
            var today = Today();
            var peopleIds = people.Select(p => p.Id).ToList();

            // SECURITY-AUDITED: SAFE — chores of the area's own molecules (or legacy chores of its own desks), bounded to the people
            // read above; the chore's own desk stamp is provenance and is never a filter.
            var chores = await ShiftCalendarQueries.ChoresOfMolecules(_db.Chores.IgnoreQueryFilters(), _db.Companies, moleculeIds)
                .Where(c => c.CanceledAt == null && c.Date >= from && c.Date <= to && peopleIds.Contains(c.UserId))
                .AsNoTracking()
                .Select(c => new { c.UserId, c.Date, c.WeightMinutes })
                .ToListAsync(ct);

            var byId = people.ToDictionary(p => p.Id);
            foreach (var chore in chores)
            {
                var person = byId[chore.UserId];
                if (chore.Date <= today) person.Done += chore.WeightMinutes; else person.Planned += chore.WeightMinutes;
                person.ItemCount++;
                person.Dates.Add(chore.Date);
            }
        }

        return new AreaData(area, molecules, desks, people, jobTypes.ToDictionary(j => j.Id));
    }

    // ---------------------------------------------------------------- names

    private static string JobTypeName(AreaData data, int key)
        => key == 0 ? "No job type"
            : data.JobTypes.TryGetValue(key, out var jt) ? OrgNames.Display(jt.Name, jt.DisplayName) : $"#{key}";

    private static FairnessName JobTypeCrumbName(AreaData data, int key)
        => key == 0 ? new FairnessName("Justice_NoJobType", "No job type", null) : new FairnessName(null, JobTypeName(data, key), null);

    private static string MoleculeName(AreaData data, int id)
    {
        var molecule = data.Molecules.FirstOrDefault(m => m.Id == id);
        return molecule is null ? $"#{id}" : OrgNames.Display(molecule.Name, molecule.DisplayName);
    }

    private static FairnessName DeskCrumbName(AreaData data, int id)
    {
        var desk = data.Desks.FirstOrDefault(d => d.Id == id);
        return desk is null
            ? new FairnessName(null, $"#{id}", null)
            : new FairnessName(null, OrgNames.Display(desk.Name, desk.DisplayName), desk.NameHe);
    }

    // ---------------------------------------------------------------- build

    public async Task<FairnessView> BuildAsync(FairnessQuery query, FairnessAccess access, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(access);

        if (query.AreaId is not int areaId) return FairnessView.Empty(query);
        var data = await LoadAsync(areaId, query.Period, ct);
        if (data is null) return FairnessView.Empty(query);

        // Step 0: the start path is only for a first load (no path asked for); a half-filled path is normalised, never replaced.
        var requested = query.Chores;
        var noPathAsked = requested is null || (requested.JobType is null && requested.MoleculeId is null && requested.CompanyId is null);
        var path = Normalize(requested) ?? (noPathAsked ? StartPath(data, query) : null) ?? new ChoresPath(null, null, null);
        var crumbs = CrumbsFor(data, path);
        var table = BuildTable(data, path, query, access);

        // Step 8: while a group level has exactly one row and it is a link, go down through it.
        while (table.RowKind != FairnessRowKind.Person && table.Rows.Count == 1 && table.Rows[0].IsDrillable)
        {
            var only = table.Rows[0];
            path = table.RowKind switch
            {
                FairnessRowKind.JobType => path with { JobType = only.Id },
                FairnessRowKind.Molecule => path with { MoleculeId = only.Id },
                _ => path with { CompanyId = only.Id },
            };
            crumbs.Add(Crumb(data, table.RowKind, only.Id, autoSkipped: true));
            table = BuildTable(data, path, query, access);
        }

        return new FairnessView(
            query,
            new FairnessName(null, OrgNames.Display(data.Area.Name, data.Area.DisplayName), null),
            [table],
            crumbs,
            [],
            false);
    }

    /// <summary>Keeps only the parts of a path that make sense together: a deeper part needs every part above it.</summary>
    private static ChoresPath? Normalize(ChoresPath? path)
    {
        if (path is null || path.JobType is null) return null;
        var molecule = path.MoleculeId;
        var desk = molecule.HasValue ? path.CompanyId : null;
        return new ChoresPath(path.JobType, molecule, desk);
    }

    private static List<FairnessCrumb> CrumbsFor(AreaData data, ChoresPath path)
    {
        var crumbs = new List<FairnessCrumb>
        {
            new(FairnessRowKind.JobType, null, new FairnessName("Justice_Breadcrumb_All", "All job types", null), false),
        };
        if (path.JobType is int jobType) crumbs.Add(Crumb(data, FairnessRowKind.JobType, jobType, autoSkipped: false));
        if (path.MoleculeId is int molecule) crumbs.Add(Crumb(data, FairnessRowKind.Molecule, molecule, autoSkipped: false));
        if (path.CompanyId is int desk) crumbs.Add(Crumb(data, FairnessRowKind.Desk, desk, autoSkipped: false));
        return crumbs;
    }

    private static FairnessCrumb Crumb(AreaData data, FairnessRowKind level, int id, bool autoSkipped) => level switch
    {
        FairnessRowKind.JobType => new FairnessCrumb(level, id, JobTypeCrumbName(data, id), autoSkipped),
        FairnessRowKind.Molecule => new FairnessCrumb(level, id, new FairnessName(null, MoleculeName(data, id), null), autoSkipped),
        _ => new FairnessCrumb(level, id, DeskCrumbName(data, id), autoSkipped),
    };

    // ---------------------------------------------------------------- start path (step 0)

    /// <summary>
    /// The drawer's first load: when no path was asked for and the host molecule is known, start at (job type, molecule): the
    /// viewer's own job type when the molecule has a doer of it, else the job type with the most doers (a tie goes to the lower sort
    /// order, then the lower id; "no job type" last). A molecule with no doers stays at the area level.
    /// </summary>
    private static ChoresPath? StartPath(AreaData data, FairnessQuery query)
    {
        if (query.PreferredMoleculeId is not int molecule) return null;

        var doers = data.People.Where(p => p.Doer && p.MoleculeId == molecule).ToList();
        if (doers.Count == 0) return null;

        if (query.ViewerJobTypeId is int viewer && doers.Any(p => p.JobTypeKey == viewer))
            return new ChoresPath(viewer, molecule, null);

        var best = doers.GroupBy(p => p.JobTypeKey)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key == 0 ? 1 : 0)
            .ThenBy(g => data.JobTypes.TryGetValue(g.Key, out var jt) ? jt.SortOrder : int.MaxValue)
            .ThenBy(g => g.Key)
            .First();
        return new ChoresPath(best.Key, molecule, null);
    }

    // ---------------------------------------------------------------- one level

    private static FairnessTable BuildTable(AreaData data, ChoresPath path, FairnessQuery query, FairnessAccess access)
    {
        IEnumerable<PersonInfo> scope = data.People;
        if (path.JobType is int jobType) scope = scope.Where(p => p.JobTypeKey == jobType);
        if (path.MoleculeId is int molecule) scope = scope.Where(p => p.MoleculeId == molecule);
        if (path.CompanyId is int desk) scope = scope.Where(p => p.DeskId == desk);
        var people = scope.ToList();

        return path.CompanyId.HasValue
            ? PeopleTable(data, path.CompanyId.Value, people)
            : GroupTable(data, path, query, access, people);
    }

    private static FairnessTable PeopleTable(AreaData data, int deskId, List<PersonInfo> people)
    {
        var doers = people.Where(p => p.Doer).ToList();
        var n = doers.Count;
        var levelTotal = doers.Sum(p => p.Total);
        var average = FairnessMath.Average(levelTotal, n);
        var flagsEnabled = FairnessMath.FlagsEnabled(false, n, n);

        FairnessRow PersonRow(PersonInfo p, bool counted) => new(
            DomId: $"p{p.Id}",
            ExportKey: null,
            Id: p.Id,
            Kind: FairnessRowKind.Person,
            Name: p.Name,
            Tag: null,
            Done: p.Done,
            Planned: p.Planned,
            People: counted ? 1 : 0,
            ItemCount: p.ItemCount,
            Expected: counted ? average : 0m,
            Difference: counted ? p.Total - average : 0m,
            DifferencePercent: counted ? FairnessMath.Percent(p.Total, average) : null,
            Flag: counted ? FairnessMath.Flag(p.Total, average, FairnessUnit.Minutes, flagsEnabled) : FlagDirection.None,
            Breakdown: [],
            Details: [],
            IsDrillable: false,
            IsLocked: false,
            AvatarUrl: JusticeAvatar.ThumbUrl(p.AvatarFileName, p.DeskId, p.Id),
            Then: null);

        var rows = Ordered(doers).Select(p => PersonRow(p, counted: true)).ToList();
        var notCounted = Ordered(people.Where(p => !p.Doer)).Select(p => PersonRow(p, counted: false)).ToList();

        return new FairnessTable(
            Id: "chores-people",
            Title: DeskCrumbName(data, deskId),
            Unit: FairnessUnit.Minutes,
            RowKind: FairnessRowKind.Person,
            BreakdownColumns: NoColumns,
            Rows: rows,
            NotCounted: notCounted,
            NotCountedPeople: notCounted.Count,
            NotCountedCollapsed: false,
            LevelTotal: levelTotal,
            CountedPeople: n,
            GroupsWithPeople: n,
            Average: average,
            EqualShare: null,
            BasisApplies: false,
            Basis: FairnessBasis.BySize,
            FlagsEnabled: flagsEnabled,
            ScaleMax: FairnessMath.ScaleMax(rows.Concat(notCounted)),
            Summary: FairnessMath.Summarize(rows, n, n, levelTotal, isGroupTable: false),
            Then: null);
    }

    private static IEnumerable<PersonInfo> Ordered(IEnumerable<PersonInfo> people)
        => people.OrderByDescending(p => p.Total)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Id);

    private static FairnessTable GroupTable(AreaData data, ChoresPath path, FairnessQuery query, FairnessAccess access, List<PersonInfo> people)
    {
        var level = path.MoleculeId.HasValue ? FairnessRowKind.Desk
            : path.JobType.HasValue ? FairnessRowKind.Molecule
            : FairnessRowKind.JobType;

        Func<PersonInfo, int> keyOf = level switch
        {
            FairnessRowKind.Desk => p => p.DeskId,
            FairnessRowKind.Molecule => p => p.MoleculeId,
            _ => p => p.JobTypeKey,
        };

        // A group exists when it has anyone at all (a doer or not); only its doers count in its figures.
        var groups = people.GroupBy(keyOf)
            .Select(g =>
            {
                var doers = g.Where(p => p.Doer).ToList();
                return new GroupFigures(g.Key, doers.Count, doers.Sum(p => p.Done), doers.Sum(p => p.Planned), doers.Sum(p => p.ItemCount));
            })
            .ToList();

        var countedPeople = groups.Sum(g => g.People);
        var levelTotal = groups.Sum(g => g.Done + g.Planned);
        var groupsWithPeople = groups.Count(g => g.People > 0);
        var flagsEnabled = FairnessMath.FlagsEnabled(true, countedPeople, groupsWithPeople);

        var rows = groups.Select(g => GroupRow(data, level, g, query.Basis, access, countedPeople, levelTotal, groupsWithPeople, flagsEnabled)).ToList();
        rows.Sort((a, b) =>
        {
            var byTotal = b.Total.CompareTo(a.Total);
            if (byTotal != 0) return byTotal;
            var byName = string.Compare(a.Name, b.Name, StringComparison.Ordinal);
            return byName != 0 ? byName : a.Id.CompareTo(b.Id);
        });

        var (id, titleKey, titleText) = level switch
        {
            FairnessRowKind.Desk => ("chores-desks", "Justice_Level_Desks", "Desks"),
            FairnessRowKind.Molecule => ("chores-molecules", "Justice_Level_Molecules", "Molecules"),
            _ => ("chores-jobtypes", "Justice_Level_JobTypes", "Job types"),
        };

        return new FairnessTable(
            Id: id,
            Title: new FairnessName(titleKey, titleText, null),
            Unit: FairnessUnit.Minutes,
            RowKind: level,
            BreakdownColumns: NoColumns,
            Rows: rows,
            NotCounted: [],
            NotCountedPeople: people.Count(p => !p.Doer),
            NotCountedCollapsed: false,
            LevelTotal: levelTotal,
            CountedPeople: countedPeople,
            GroupsWithPeople: groupsWithPeople,
            Average: FairnessMath.Average(levelTotal, countedPeople),
            EqualShare: groupsWithPeople > 0 ? levelTotal / groupsWithPeople : 0m,
            BasisApplies: true,
            Basis: query.Basis,
            FlagsEnabled: flagsEnabled,
            ScaleMax: FairnessMath.ScaleMax(rows),
            Summary: FairnessMath.Summarize(rows, countedPeople, groupsWithPeople, levelTotal, isGroupTable: true),
            Then: null);
    }

    private sealed record GroupFigures(int Key, int People, decimal Done, decimal Planned, int ItemCount);

    private static FairnessRow GroupRow(
        AreaData data, FairnessRowKind level, GroupFigures g, FairnessBasis basis, FairnessAccess access,
        int countedPeople, decimal levelTotal, int groupsWithPeople, bool flagsEnabled)
    {
        var total = g.Done + g.Planned;
        var expected = FairnessMath.Expected(basis, levelTotal, countedPeople, groupsWithPeople, g.People);

        string domId, name;
        string? exportKey = null;
        var drillable = g.People > 0;
        var locked = false;
        switch (level)
        {
            case FairnessRowKind.Desk:
            {
                var desk = data.Desks.First(d => d.Id == g.Key);
                domId = $"d{g.Key}";
                name = OrgNames.Desk(desk.Name, desk.DisplayName, desk.NameHe);
                exportKey = desk.Name;
                drillable = g.People > 0 && access.DrillableCompanyIds.Contains(g.Key);
                locked = g.People > 0 && !drillable;
                break;
            }
            case FairnessRowKind.Molecule:
            {
                var molecule = data.Molecules.First(m => m.Id == g.Key);
                domId = $"m{g.Key}";
                name = OrgNames.Display(molecule.Name, molecule.DisplayName);
                exportKey = molecule.Name;
                drillable = g.People > 0 && access.DrillableMoleculeIds.Contains(g.Key);
                locked = g.People > 0 && !drillable;
                break;
            }
            default:
                domId = $"j{g.Key}";
                name = JobTypeName(data, g.Key);
                break;
        }

        return new FairnessRow(
            DomId: domId,
            ExportKey: exportKey,
            Id: g.Key,
            Kind: level,
            Name: name,
            Tag: null,
            Done: g.Done,
            Planned: g.Planned,
            People: g.People,
            ItemCount: g.ItemCount,
            Expected: expected,
            Difference: total - expected,
            DifferencePercent: FairnessMath.Percent(total, expected),
            Flag: FairnessMath.GroupFlag(total, expected, FairnessUnit.Minutes, flagsEnabled, g.People),
            Breakdown: [],
            Details: [],
            IsDrillable: drillable,
            IsLocked: locked,
            AvatarUrl: null,
            Then: null);
    }

    // ---------------------------------------------------------------- where to focus

    public async Task<IReadOnlyList<FocusItem>> FocusAsync(FairnessQuery query, int? hostMoleculeId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (hostMoleculeId is not int moleculeId) return [];

        var areaId = query.AreaId
            ?? await _db.Molecules.AsNoTracking().Where(m => m.Id == moleculeId).Select(m => (int?)m.AreaId).FirstOrDefaultAsync(ct);
        if (areaId is not int area) return [];

        var data = await LoadAsync(area, query.Period, ct);
        if (data is null || data.Molecules.All(m => m.Id != moleculeId)) return [];

        var today = Today();
        var from = today > query.Period.From ? today : query.Period.From;
        var to = query.Period.To;
        if (from > to) return [];

        // The molecule's doers, each against the average of their own people-level group (same job type, same desk).
        var doers = data.People.Where(p => p.Doer).ToList();
        var groupAverage = doers.GroupBy(p => (p.JobTypeKey, p.DeskId))
            .ToDictionary(g => g.Key, g => FairnessMath.Average(g.Sum(p => p.Total), g.Count()));

        var items = new List<FocusItem>();
        var below = doers.Where(p => p.MoleculeId == moleculeId && p.Total < groupAverage[(p.JobTypeKey, p.DeskId)])
            .OrderBy(p => p.Total - groupAverage[(p.JobTypeKey, p.DeskId)])
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Id);

        foreach (var person in below)
        {
            var date = NextFreeDate(person, from, to);
            if (date is null) continue;

            items.Add(new FocusItem(
                new UnfilledHole(
                    Kind: "chore",
                    ShiftInstanceId: null,
                    Date: date.Value,
                    Label: $"{date.Value:ddd MMM d} — {person.Name}",
                    Deficit: 1,
                    CompanyId: person.DeskId,
                    JobTypeId: null,
                    DutyTypeValue: null,
                    UserId: person.Id),
                new FairnessName(null, person.Name, null),
                hostMoleculeId));
            if (items.Count == FocusTopN) break;
        }
        return items;
    }

    /// <summary>The first date in [from, to] on which the person has no chore (canceled chores are not loaded), or null.</summary>
    private static DateOnly? NextFreeDate(PersonInfo person, DateOnly from, DateOnly to)
    {
        var date = from;
        for (var i = 0; i < MaxFreeDateSearchDays && date <= to; i++, date = date.AddDays(1))
            if (!person.Dates.Contains(date)) return date;
        return null;
    }
}
