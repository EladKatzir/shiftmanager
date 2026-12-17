using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Services;

/// <summary>
/// Implementation of <see cref="IJusticeService"/> (plan 10). It is a thin façade:
///   1. <see cref="GetFairnessViewAsync"/> and <see cref="GetWhereToFocusAsync"/> hand the query to the builder of the tab (Shifts,
///      Chores or On-call, one <see cref="IFairnessBuilder"/> each) and, with a compare period, merge the two builds.
///   2. <see cref="GetEligibleCandidatesAsync"/>, <see cref="IsWithinReachAsync"/> and <see cref="PreviewImpactAsync"/> are the
///      "who could fill this hole" helper of the calendar drawer; the figures of each candidate come from the same builders, so
///      the helper and the tab never disagree.
/// The pre-redesign views (rows against capacity targets, sparklines, A/B deltas, the in-context payload) were retired in B6.
/// </summary>
public class JusticeService : IJusticeService
{
    private readonly AppDbContext _db;
    private readonly IShiftAssignmentService _shiftAssignmentService;
    private readonly IChoreService _choreService;
    private readonly IOnDutyService _onDutyService;
    private readonly TimeProvider _time;
    // Justice redesign (B1): one builder per tab behind GetFairnessViewAsync / GetWhereToFocusAsync.
    private readonly IFairnessBuilder _shiftsBuilder;
    private readonly IFairnessBuilder _choresBuilder;
    private readonly IFairnessBuilder _onCallBuilder;

    public JusticeService(
        AppDbContext db,
        IShiftAssignmentService shiftAssignmentService,
        IChoreService choreService,
        IOnDutyService onDutyService,
        TimeProvider? time = null,
        ICompanyLocalizationService? names = null,
        ITenantResolver? tenantResolver = null)
        : this(db, shiftAssignmentService, choreService, onDutyService, time, names, tenantResolver, null, null, null)
    {
    }

    /// <summary>
    /// Test seam of the redesign: the same service with its tab builders swapped for fakes. Internal on purpose, so the
    /// DI container (which only sees public constructors) keeps using the one above; a null builder is the real one.
    /// </summary>
    internal JusticeService(
        AppDbContext db,
        IShiftAssignmentService shiftAssignmentService,
        IChoreService choreService,
        IOnDutyService onDutyService,
        TimeProvider? time,
        ICompanyLocalizationService? names,
        ITenantResolver? tenantResolver,
        IFairnessBuilder? shiftsBuilder,
        IFairnessBuilder? choresBuilder,
        IFairnessBuilder? onCallBuilder)
    {
        _db = db;
        _shiftAssignmentService = shiftAssignmentService;
        _choreService = choreService;
        _onDutyService = onDutyService;
        _time = time ?? TimeProvider.System;
        _shiftsBuilder = shiftsBuilder ?? new ShiftsFairnessBuilder(db, _time, names, tenantResolver);
        _choresBuilder = choresBuilder ?? new ChoresFairnessBuilder(db, _time, names, tenantResolver);
        _onCallBuilder = onCallBuilder ?? new OnCallFairnessBuilder(db, _time, names, tenantResolver);
    }

    // -----------------------------------------------------------------------------------
    // Avatar URL helper — see project-memory rule: cross-company avatars must use the user's
    // own CompanyId, NOT the caller's tenant.
    // -----------------------------------------------------------------------------------

    private static string? BuildAvatarThumbUrl(string? avatarFileName, int userCompanyId, int userId)
        => JusticeAvatar.ThumbUrl(avatarFileName, userCompanyId, userId);

    // ===============================================================================
    // Phase 2b — eligibility ranking
    // ===============================================================================

    public async Task<EligibleCandidatesViewModel> GetEligibleCandidatesAsync(HoleSelector hole, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hole);

        // Who may be offered (plan 10, 4.9): exactly the pre-redesign reach, kept bit for bit.
        var reach = await ResolveReachAsync(hole, ct);
        if (reach.Count == 0)
            return new EligibleCandidatesViewModel(hole, new List<RankedCandidate>(), new List<RankedCandidate>());

        // Which average each candidate is measured against: the group their own work counts in.
        var figures = await MeasureAsync(hole, reach, ct);

        var candidates = new List<RankedCandidate>();
        var blocked = new List<RankedCandidate>();

        foreach (var u in reach)
        {
            CandidateEligibility eligibility = hole.Kind switch
            {
                "shift" when hole.ShiftInstanceId is int shiftInstanceId
                    => await CheckShiftEligibilityAsync(u.Id, shiftInstanceId),
                "chore" when hole.MoleculeId is int chMid
                    => await CheckChoreEligibilityAsync(u.Id, hole.Date, chMid, ct),
                "onduty" when hole.MoleculeId is int odMid && hole.DutyTypeValue is int dtv
                    => await CheckOnDutyEligibilityAsync(u.Id, hole.Date, (Models.Support.OnDutyType)dtv, odMid, ct),
                _ => new CandidateEligibility(false, null, new List<string>())
            };

            var f = figures.GetValueOrDefault(u.Id) ?? CandidateFigures.None(figures.Unit);
            var candidate = new RankedCandidate(
                UserId: u.Id,
                DisplayName: u.DisplayName ?? $"#{u.Id}",
                AvatarUrl: BuildAvatarThumbUrl(u.AvatarFileName, u.CompanyId, u.Id),
                Total: f.Total,
                Average: f.Average,
                Difference: f.Total - f.Average,
                Flag: f.InPool ? FairnessMath.Flag(f.Total, f.Average, f.Unit, f.FlagsEnabled) : FlagDirection.None,
                Unit: f.Unit,
                InPool: f.InPool,
                Eligibility: eligibility);

            if (eligibility.IsHardBlocked) blocked.Add(candidate);
            else candidates.Add(candidate);
        }

        // Rank: the people the average is about first, then the fewest against that average, then by name.
        candidates = candidates
            .OrderByDescending(c => c.InPool)
            .ThenBy(c => c.Difference)
            .ThenBy(c => c.DisplayName, StringComparer.CurrentCulture)
            .ThenBy(c => c.UserId)
            .ToList();

        return new EligibleCandidatesViewModel(hole, candidates, blocked);
    }

    // ----- helper reach (who is listed) ------------------------------------------------------------------------------

    private sealed record ReachUser(int Id, string? DisplayName, string? AvatarFileName, int CompanyId, int? JobTypeId);

    public async Task<bool> IsWithinReachAsync(HoleSelector hole, int userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hole);
        var reach = await ResolveReachAsync(hole, ct);
        return reach.Any(u => u.Id == userId);
    }

    /// <summary>
    /// The people the helper may offer, today's rule kept as it was (plan 10, 4.9): shift = the active non-group shift-doers of the
    /// instance's desk, chore = the active non-group people of the target's desk; a desk with nobody falls back to every active user
    /// of it; on-duty = every active user of the non-headquarters desks of the host molecule. For a shift the job-type cut runs AFTER
    /// the fallback was decided.
    /// </summary>
    private async Task<List<ReachUser>> ResolveReachAsync(HoleSelector hole, CancellationToken ct)
    {
        // SECURITY-AUDITED: SAFE — the candidates are people of ONE desk (shift, chore) or of the desks of ONE molecule (on-duty), which the
        // host page already authorized for this viewer before it built the selector (molecule gate, instance / target re-verification);
        // only ids, names, the avatar file, the desk and the job type are read. The same reach is what IsWithinReachAsync answers for a preview.
        var users = _db.Users.IgnoreQueryFilters().Where(u => u.IsActive);

        List<ReachUser> rows;
        if (hole.Kind == "onduty")
        {
            if (hole.MoleculeId is not int moleculeId) return new List<ReachUser>();
            // SECURITY-AUDITED: SAFE — the desks of the one molecule the host page authorized; ids only (headquarters excluded, Issue 12).
            var deskIds = _db.Companies.IgnoreQueryFilters()
                .Where(c => c.MoleculeId == moleculeId && !c.IsHeadquarters)
                .Select(c => c.Id);
            rows = await users.Where(u => deskIds.Contains(u.CompanyId))
                .Select(u => new ReachUser(u.Id, u.DisplayName, u.AvatarFileName, u.CompanyId, u.JobTypeId))
                .AsNoTracking().ToListAsync(ct);
            return rows;
        }

        if (hole.CompanyId is not int desk) return new List<ReachUser>();
        var ofDesk = users.Where(u => u.CompanyId == desk);
        var primary = ofDesk.Where(u => u.AccountType != AccountType.GroupUser);
        if (hole.Kind == "shift") primary = primary.Where(u => u.DoesShifts);

        rows = await primary
            .Select(u => new ReachUser(u.Id, u.DisplayName, u.AvatarFileName, u.CompanyId, u.JobTypeId))
            .AsNoTracking().ToListAsync(ct);
        if (rows.Count == 0)
        {
            rows = await ofDesk
                .Select(u => new ReachUser(u.Id, u.DisplayName, u.AvatarFileName, u.CompanyId, u.JobTypeId))
                .AsNoTracking().ToListAsync(ct);
        }

        if (hole.Kind == "shift" && hole.JobTypeId is int jt)
            rows = rows.Where(u => u.JobTypeId == null || u.JobTypeId == jt).ToList();
        return rows;
    }

    // ----- helper comparison groups (which average each candidate is measured against) ---------------------------------

    /// <summary>One candidate's figures in their own comparison group (raw base units).</summary>
    private sealed record CandidateFigures(decimal Total, bool InPool, decimal GroupSum, int GroupPeople, decimal Average, bool FlagsEnabled, FairnessUnit Unit)
    {
        public static CandidateFigures None(FairnessUnit unit) => new(0m, false, 0m, 0, 0m, false, unit);
    }

    /// <summary>The figures of every candidate asked for, plus the unit the hole's group counts in.</summary>
    private sealed class GroupMeasure
    {
        public required FairnessUnit Unit { get; init; }
        public Dictionary<int, CandidateFigures> ByUser { get; } = new();
        public CandidateFigures? GetValueOrDefault(int userId) => ByUser.GetValueOrDefault(userId);
    }

    private static FairnessUnit UnitOf(string kind) => kind switch
    {
        "chore" => FairnessUnit.Minutes,
        "onduty" => FairnessUnit.Days,
        _ => FairnessUnit.Shifts,
    };

    /// <summary>
    /// Builds the comparison group of the hole with the SAME builder the tab uses, unrestricted (the helper needs every member to get
    /// the average), and reads each candidate out of it: a member keeps their row's total; a non-member gets their own total in the
    /// period and a zero-sized claim on the group.
    /// </summary>
    private async Task<GroupMeasure> MeasureAsync(HoleSelector hole, IReadOnlyList<ReachUser> candidates, CancellationToken ct)
    {
        var measure = new GroupMeasure { Unit = UnitOf(hole.Kind) };
        var ids = candidates.Select(c => c.Id).ToList();

        switch (hole.Kind)
        {
            case "shift":
            {
                FairnessTable? table = null;
                if (hole.MoleculeId is int molecule)
                {
                    var view = await GetFairnessViewAsync(
                        new FairnessQuery(FairnessTab.Shifts, hole.Period, molecule, hole.GroupJobTypeId, hole.AreaId, null),
                        FairnessAccess.Unrestricted, ct);
                    table = view.Tables.Count > 0 ? view.Tables[0] : null;
                }
                var members = MembersOf(table);
                var outsiders = ids.Where(id => !members.ContainsKey(id)).ToList();
                var own = outsiders.Count == 0 ? new Dictionary<int, decimal>() : await OwnShiftTotalsAsync(hole, outsiders, ct);
                Fill(measure, ids, table, members, own);
                break;
            }
            case "chore":
            {
                // One build per distinct (job type, desk) among the candidates: each is measured against their own people-level group.
                foreach (var group in candidates.GroupBy(c => (Jt: c.JobTypeId ?? 0, Desk: c.CompanyId)))
                {
                    FairnessTable? table = null;
                    if (hole.AreaId is int area && hole.MoleculeId is int molecule)
                    {
                        var view = await GetFairnessViewAsync(
                            new FairnessQuery(FairnessTab.Chores, hole.Period, null, null, area, new ChoresPath(group.Key.Jt, molecule, group.Key.Desk)),
                            FairnessAccess.Unrestricted, ct);
                        table = view.Tables.Count > 0 ? view.Tables[0] : null;
                    }
                    var members = MembersOf(table);
                    var inTable = table is null ? new Dictionary<int, decimal>() : table.NotCounted.ToDictionary(r => r.Id, r => r.Total);
                    var rest = group.Select(c => c.Id).Where(id => !members.ContainsKey(id) && !inTable.ContainsKey(id)).ToList();
                    var own = rest.Count == 0 ? new Dictionary<int, decimal>() : await OwnChoreTotalsAsync(hole, rest, ct);
                    foreach (var pair in inTable) own[pair.Key] = pair.Value;
                    Fill(measure, group.Select(c => c.Id).ToList(), table, members, own);
                }
                break;
            }
            default:
            {
                FairnessTable? table = null;
                if (hole.AreaId is int area && hole.DutyTypeValue is int dutyType)
                {
                    var view = await GetFairnessViewAsync(
                        new FairnessQuery(FairnessTab.OnCall, hole.Period, null, null, area, null),
                        FairnessAccess.Unrestricted, ct);
                    table = view.Tables.FirstOrDefault(t => t.Id == "oncall-" + dutyType.ToString(CultureInfo.InvariantCulture));
                }
                var members = MembersOf(table);
                var outsiders = ids.Where(id => !members.ContainsKey(id)).ToList();
                var own = outsiders.Count == 0 ? new Dictionary<int, decimal>() : await OwnDutyDaysAsync(hole, outsiders, ct);
                Fill(measure, ids, table, members, own);
                break;
            }
        }
        return measure;
    }

    /// <summary>The people rows of a table (the counted members), by user id.</summary>
    private static Dictionary<int, decimal> MembersOf(FairnessTable? table)
        => table is null
            ? new Dictionary<int, decimal>()
            : table.Rows.Where(r => r.Kind == FairnessRowKind.Person).ToDictionary(r => r.Id, r => r.Total);

    private static void Fill(GroupMeasure measure, IReadOnlyList<int> ids, FairnessTable? table,
        Dictionary<int, decimal> members, IReadOnlyDictionary<int, decimal> own)
    {
        var sum = table?.LevelTotal ?? 0m;
        var people = table?.CountedPeople ?? 0;
        var average = table?.Average ?? 0m;
        var flags = table?.FlagsEnabled ?? false;
        var unit = table?.Unit ?? measure.Unit;
        foreach (var id in ids)
        {
            var member = members.TryGetValue(id, out var memberTotal);
            measure.ByUser[id] = new CandidateFigures(
                member ? memberTotal : own.GetValueOrDefault(id), member, sum, people, average, flags, unit);
        }
    }

    // The own totals of people outside the group: the same sources the builders read, restricted to the person.

    private async Task<Dictionary<int, decimal>> OwnShiftTotalsAsync(HoleSelector hole, IReadOnlyCollection<int> userIds, CancellationToken ct)
    {
        if (hole.MoleculeId is not int moleculeId) return new Dictionary<int, decimal>();
        var from = hole.Period.From;
        var to = hole.Period.To;
        var jobTypeId = hole.GroupJobTypeId;
        // SECURITY-AUDITED: SAFE — assignments of the listed candidates (people of the authorized desk) in the host molecule's own shift types and the period.
        var rows = await ShiftCalendarQueries.AssignmentsForCalendar(PersonShiftQueries.AssignmentsOfUsers(_db, userIds.ToList()), moleculeId, jobTypeId)
            .Where(sa => sa.ShiftInstance.WorkDate >= from && sa.ShiftInstance.WorkDate <= to
                && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_HOME
                && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_HOME_AM
                && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_HOME_PM
                && sa.ShiftInstance.ShiftType.Key != ShiftType.KEY_OFFLINE)
            .AsNoTracking()
            .Select(sa => sa.UserId!.Value)
            .ToListAsync(ct);
        return rows.GroupBy(id => id).ToDictionary(g => g.Key, g => (decimal)g.Count());
    }

    private async Task<Dictionary<int, decimal>> OwnChoreTotalsAsync(HoleSelector hole, IReadOnlyCollection<int> userIds, CancellationToken ct)
    {
        if (hole.MoleculeId is not int moleculeId) return new Dictionary<int, decimal>();
        var from = hole.Period.From;
        var to = hole.Period.To;
        var ids = userIds.ToList();
        // SECURITY-AUDITED: SAFE — chores of the listed candidates (people of the authorized desk) in the host molecule and the period.
        var rows = await ShiftCalendarQueries.ChoresOfMolecules(_db.Chores.IgnoreQueryFilters(), _db.Companies, new[] { moleculeId })
            .Where(c => c.CanceledAt == null && c.Date >= from && c.Date <= to && ids.Contains(c.UserId))
            .AsNoTracking()
            .Select(c => new { c.UserId, c.WeightMinutes })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => (decimal)g.Sum(r => r.WeightMinutes));
    }

    private async Task<Dictionary<int, decimal>> OwnDutyDaysAsync(HoleSelector hole, IReadOnlyCollection<int> userIds, CancellationToken ct)
    {
        if (hole.DutyTypeValue is not int dutyType) return new Dictionary<int, decimal>();
        var from = hole.Period.From;
        var to = hole.Period.To;
        var ids = userIds.ToList();
        var type = (Models.Support.OnDutyType)dutyType;
        // SECURITY-AUDITED: SAFE — OnDuties is a global table with no query filter; the read is bounded by the listed candidates, the duty type and the period.
        var rows = await _db.OnDuties.AsNoTracking()
            .Where(d => d.CanceledAt == null && d.Type == type && d.Date >= from && d.Date <= to && ids.Contains(d.UserId))
            .Select(d => d.UserId)
            .ToListAsync(ct);
        return rows.GroupBy(id => id).ToDictionary(g => g.Key, g => (decimal)g.Count());
    }

    private async Task<CandidateEligibility> CheckShiftEligibilityAsync(int userId, int shiftInstanceId)
    {
        var validation = await _shiftAssignmentService.ValidateShiftAssignmentAsync(userId, shiftInstanceId);
        if (validation.Errors.Count > 0)
        {
            return new CandidateEligibility(
                IsHardBlocked: true,
                HardBlockReason: validation.Errors[0].Message,
                WarningKeys: validation.Warnings.Select(w => w.Message).ToList());
        }
        return new CandidateEligibility(
            IsHardBlocked: false,
            HardBlockReason: null,
            WarningKeys: validation.Warnings.Select(w => w.Message).ToList());
    }

    /// <summary>
    /// Phase 2d real validation for chores. Replaces the prior degraded path. Delegates entirely
    /// to <see cref="IChoreService.ValidateChoreAssignmentAsync"/> which routes through BusyService —
    /// same authority that the actual chore POST handler uses, so warnings here are the same
    /// warnings the user will see on "Make it real".
    /// </summary>
    private async Task<CandidateEligibility> CheckChoreEligibilityAsync(int userId, DateOnly date, int moleculeId, CancellationToken ct)
    {
        var v = await _choreService.ValidateChoreAssignmentAsync(userId, date, moleculeId, choreTypeId: null, overrideToken: null, ct);
        if (v.Errors.Count > 0)
        {
            return new CandidateEligibility(
                IsHardBlocked: true,
                HardBlockReason: v.Errors[0].Message,
                WarningKeys: v.Warnings.Select(w => w.Message).ToList());
        }
        return new CandidateEligibility(
            IsHardBlocked: false,
            HardBlockReason: null,
            WarningKeys: v.Warnings.Select(w => w.Message).ToList());
    }

    /// <summary>
    /// Phase 2d real validation for on-duty. Replaces the prior degraded path. The
    /// <paramref name="moleculeId"/> here is the same value the JS-side "Make it real" will pass
    /// in the POST body so HMAC override-token canonical forms match.
    /// </summary>
    private async Task<CandidateEligibility> CheckOnDutyEligibilityAsync(int userId, DateOnly date, Models.Support.OnDutyType type, int moleculeId, CancellationToken ct)
    {
        var v = await _onDutyService.ValidateOnDutyAssignmentAsync(userId, date, type, moleculeId, overrideToken: null, ct);
        if (v.Errors.Count > 0)
        {
            return new CandidateEligibility(
                IsHardBlocked: true,
                HardBlockReason: v.Errors[0].Message,
                WarningKeys: v.Warnings.Select(w => w.Message).ToList());
        }
        return new CandidateEligibility(
            IsHardBlocked: false,
            HardBlockReason: null,
            WarningKeys: v.Warnings.Select(w => w.Message).ToList());
    }

    // ===============================================================================
    // Phase 2c — what-if preview (in-memory recompute, no DB write)
    // ===============================================================================

    public async Task<ImpactPreviewViewModel> PreviewImpactAsync(SimulatedAssignment sim, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var hole = sim.Hole;
        var unit = UnitOf(hole.Kind);

        // SECURITY-AUDITED: SAFE — one person looked up by id to find their desk and job type; the host handler gated the molecule and checked
        // the person is inside the hole's reach (IsWithinReachAsync, a Chores preview by the target's molecule) before asking, and nothing of
        // the row but the figures computed from it leaves the service.
        var user = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == sim.UserId)
            .Select(u => new ReachUser(u.Id, u.DisplayName, u.AvatarFileName, u.CompanyId, u.JobTypeId))
            .FirstOrDefaultAsync(ct);
        if (user is null)
            return new ImpactPreviewViewModel(0m, 0m, 0m, 0m, FlagDirection.None, FlagDirection.None, 0m, unit, false);

        var measure = await MeasureAsync(hole, new[] { user }, ct);
        var f = measure.GetValueOrDefault(user.Id) ?? CandidateFigures.None(unit);
        var add = await AddedAmountAsync(sim, ct);

        var totalAfter = f.Total + add;
        decimal averageAfter;
        var flagBefore = FlagDirection.None;
        var flagAfter = FlagDirection.None;

        if (f.InPool)
        {
            // A member: the group's sum grows by the new work, its size is unchanged.
            averageAfter = f.GroupPeople > 0 ? (f.GroupSum + add) / f.GroupPeople : 0m;
            flagBefore = FairnessMath.Flag(f.Total, f.Average, f.Unit, f.FlagsEnabled);
            flagAfter = FairnessMath.Flag(totalAfter, averageAfter, f.Unit, f.FlagsEnabled);
        }
        else if (hole.Kind == "onduty")
        {
            // On-call: the duty puts the person in the pool (it starts at the first assignment), so the group grows by one.
            var people = f.GroupPeople + 1;
            averageAfter = (f.GroupSum + f.Total + add) / people;
            flagAfter = FairnessMath.Flag(totalAfter, averageAfter, f.Unit, FairnessMath.FlagsEnabled(false, people, people));
        }
        else
        {
            // Shift / chore outside the group: their work does not count in this average, so the average and the tag stay as they are.
            averageAfter = f.Average;
        }

        return new ImpactPreviewViewModel(
            TotalBefore: f.Total,
            TotalAfter: totalAfter,
            AverageBefore: f.Average,
            AverageAfter: averageAfter,
            FlagBefore: flagBefore,
            FlagAfter: flagAfter,
            DifferenceAfter: totalAfter - averageAfter,
            Unit: f.Unit,
            InPool: f.InPool);
    }

    /// <summary>What the hole adds in the group's unit: one shift or one day, or a chore's weight in minutes (the type's default, else the global one).</summary>
    private async Task<decimal> AddedAmountAsync(SimulatedAssignment sim, CancellationToken ct)
    {
        if (sim.Hole.Kind != "chore") return 1m;

        int? defaultWeight = null;
        if (sim.ChoreTypeId is int choreTypeId && sim.Hole.MoleculeId is int moleculeId)
        {
            // SECURITY-AUDITED: SAFE — one chore type by id, accepted only when it belongs to the host molecule; only its default weight is read.
            defaultWeight = await _db.ChoreTypes.IgnoreQueryFilters().AsNoTracking()
                .Where(t => t.Id == choreTypeId && t.MoleculeId == moleculeId)
                .Select(t => t.DefaultWeightMinutes)
                .FirstOrDefaultAsync(ct);
        }
        return ChoreService.ResolveWeightMinutes(null, null, defaultWeight);
    }

    // ===============================================================================
    // Justice redesign (B1) — the façade over the three tab builders
    // ===============================================================================

    public async Task<FairnessView> GetFairnessViewAsync(FairnessQuery query, FairnessAccess access, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(access);

        var builder = BuilderFor(query.Tab);
        var now = await builder.BuildAsync(query with { Compare = null }, access, ct);
        if (query.Compare is not { } compare) return now;

        // The second build runs strictly after the first: both use this service's one AppDbContext, which is not
        // thread-safe. Same access instance, so both periods draw the same rows as links.
        var thenQuery = query with
        {
            Period = new FairnessPeriod(FairnessPeriodKind.Custom, compare.From, compare.To, false),
            Compare = null,
        };
        var then = await builder.BuildAsync(thenQuery, access, ct);
        return FairnessCompareMerge.Merge(now, then, compare);
    }

    public Task<IReadOnlyList<FocusItem>> GetWhereToFocusAsync(FairnessQuery query, int? hostMoleculeId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return BuilderFor(query.Tab).FocusAsync(query, hostMoleculeId, ct);
    }

    private IFairnessBuilder BuilderFor(FairnessTab tab) => tab switch
    {
        FairnessTab.Chores => _choresBuilder,
        FairnessTab.OnCall => _onCallBuilder,
        _ => _shiftsBuilder,
    };
}
