using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ShiftManager.Services.Annotations;

/// <summary>The four calendars annotations live on (05 §3). Integer values are stored and keyed.</summary>
public enum AnnotationCalendarKind
{
    Shifts = 1,
    Chores = 2,
    OnDuty = 3,
    Overview = 4
}

/// <summary>The cells of a calendar an annotation can sit on. Wire names: "header" | "person" | "slot" | "duty".
/// Integer values are stored and keyed (<see cref="CellAnchor.AnchorKey"/>).</summary>
public enum AnnotationAnchorKind
{
    /// <summary>The date column header. TargetId 0.</summary>
    DateHeader = 1,

    /// <summary>A person's day. TargetId = the subject's user id.</summary>
    PersonDay = 2,

    /// <summary>A shift row's day (Shifts only). TargetId = the shift type id.</summary>
    ShiftSlot = 3,

    /// <summary>A duty row's day (On-Duty only). TargetId = the duty TypeValue.</summary>
    DutySlot = 4
}

/// <summary>
/// Which calendar — and, for Shifts, which level of it — an annotation belongs to (05 §3). Its
/// <see cref="ScopeKey"/> is the storage identity, so every instance is valid by construction: only the factories
/// and <see cref="TryParse"/> make one, and both refuse ids that have no key.
/// <list type="bullet">
/// <item>Shifts (molecule, job type) [+ tab]: <c>shifts:{m}:{jt}</c>, <c>shifts:{m}:tech</c> for a Tech molecule
/// (no job type — decided by <c>Molecule.Type</c>, never inferred from a missing job type), <c>…:tab{id}</c> for a
/// tab level. No tab = the calendar level ("All").</item>
/// <item>Chores (molecule): <c>chores:{m}</c>; On-Duty (area): <c>onduty:{a}</c>; Overview (desk):
/// <c>overview:{c}</c>.</item>
/// </list>
/// Whether the calendar exists, and whether a caller may see it, is not decided here: see
/// <see cref="ICalendarScopeResolver"/> and <see cref="ICalendarAnchorValidator"/>.
/// </summary>
public sealed record CalendarRef
{
    // ASCII digits only ([0-9], not \d, which matches every Unicode digit), whole string only (\A…\z, not ^…$,
    // because $ also matches before a trailing newline), no leading zero: one calendar, one spelling.
    private const string Id = "[1-9][0-9]*";
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex ShiftsPattern = new(
        $@"\Ashifts:(?<m>{Id}):(?:(?<tech>tech)|(?<jt>{Id}))(?::tab(?<tab>{Id}))?\z",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, MatchTimeout);
    private static readonly Regex SingleIdPattern = new(
        $@"\A(?<kind>chores|onduty|overview):(?<id>{Id})\z",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, MatchTimeout);

    private CalendarRef(AnnotationCalendarKind kind, int? moleculeId, int? jobTypeId, int? areaId, int? deskCompanyId,
        int? tabId)
    {
        Kind = kind;
        MoleculeId = moleculeId;
        JobTypeId = jobTypeId;
        AreaId = areaId;
        DeskCompanyId = deskCompanyId;
        TabId = tabId;
        ScopeKey = kind switch
        {
            AnnotationCalendarKind.Shifts => ShiftsKey(moleculeId, jobTypeId, tabId),
            AnnotationCalendarKind.Chores => string.Create(CultureInfo.InvariantCulture, $"chores:{moleculeId}"),
            AnnotationCalendarKind.OnDuty => string.Create(CultureInfo.InvariantCulture, $"onduty:{areaId}"),
            AnnotationCalendarKind.Overview => string.Create(CultureInfo.InvariantCulture, $"overview:{deskCompanyId}"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown calendar kind.")
        };
    }

    public AnnotationCalendarKind Kind { get; }

    /// <summary>Shifts and Chores.</summary>
    public int? MoleculeId { get; }

    /// <summary>Shifts only; null = the Tech calendar of a Tech molecule.</summary>
    public int? JobTypeId { get; }

    /// <summary>On-Duty only.</summary>
    public int? AreaId { get; }

    /// <summary>Overview only.</summary>
    public int? DeskCompanyId { get; }

    /// <summary>Shifts only; null = the calendar level ("All").</summary>
    public int? TabId { get; }

    /// <summary>"shifts:1:1" | "shifts:1:1:tab2" | "shifts:6:tech" | "chores:1" | "onduty:1" | "overview:1".</summary>
    public string ScopeKey { get; }

    /// <summary>The <see cref="ScopeKey"/> of <see cref="CalendarLevel"/>: without the tab part ("shifts:1:1" for
    /// both levels); equal to <see cref="ScopeKey"/> for every other kind.</summary>
    public string CalendarKey => CalendarLevel.ScopeKey;

    /// <summary>The same calendar without a tab (itself when it has none).</summary>
    public CalendarRef CalendarLevel => TabId.HasValue
        ? new CalendarRef(Kind, MoleculeId, JobTypeId, AreaId, DeskCompanyId, tabId: null)
        : this;

    /// <summary>A Shifts calendar. <paramref name="jobTypeId"/> null is the Tech calendar of a Tech molecule.</summary>
    /// <exception cref="ArgumentOutOfRangeException">An id is not positive.</exception>
    public static CalendarRef Shifts(int moleculeId, int? jobTypeId, int? tabId = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(moleculeId);
        if (jobTypeId.HasValue)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(jobTypeId.Value, nameof(jobTypeId));
        if (tabId.HasValue)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tabId.Value, nameof(tabId));
        return new CalendarRef(AnnotationCalendarKind.Shifts, moleculeId, jobTypeId, null, null, tabId);
    }

    /// <exception cref="ArgumentOutOfRangeException"><paramref name="moleculeId"/> is not positive.</exception>
    public static CalendarRef Chores(int moleculeId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(moleculeId);
        return new CalendarRef(AnnotationCalendarKind.Chores, moleculeId, null, null, null, null);
    }

    /// <exception cref="ArgumentOutOfRangeException"><paramref name="areaId"/> is not positive.</exception>
    public static CalendarRef OnDuty(int areaId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(areaId);
        return new CalendarRef(AnnotationCalendarKind.OnDuty, null, null, areaId, null, null);
    }

    /// <exception cref="ArgumentOutOfRangeException"><paramref name="deskCompanyId"/> is not positive.</exception>
    public static CalendarRef Overview(int deskCompanyId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(deskCompanyId);
        return new CalendarRef(AnnotationCalendarKind.Overview, null, null, null, deskCompanyId, null);
    }

    /// <summary>Parses a client ScopeKey strictly: exactly the canonical spelling, ASCII digits, no whitespace, no
    /// leading zero, ids within <see cref="int"/>. Never throws.</summary>
    public static bool TryParse([NotNullWhen(true)] string? scopeKey, [NotNullWhen(true)] out CalendarRef? calendar)
    {
        calendar = null;
        if (string.IsNullOrEmpty(scopeKey))
            return false;

        try
        {
            var shifts = ShiftsPattern.Match(scopeKey);
            if (shifts.Success)
            {
                if (!TryParseId(shifts.Groups["m"].Value, out var moleculeId))
                    return false;
                int? jobTypeId = null;
                if (!shifts.Groups["tech"].Success)
                {
                    if (!TryParseId(shifts.Groups["jt"].Value, out var parsedJobType))
                        return false;
                    jobTypeId = parsedJobType;
                }
                int? tabId = null;
                if (shifts.Groups["tab"].Success)
                {
                    if (!TryParseId(shifts.Groups["tab"].Value, out var parsedTab))
                        return false;
                    tabId = parsedTab;
                }
                calendar = Shifts(moleculeId, jobTypeId, tabId);
                return true;
            }

            var single = SingleIdPattern.Match(scopeKey);
            if (!single.Success || !TryParseId(single.Groups["id"].Value, out var id))
                return false;
            calendar = single.Groups["kind"].Value switch
            {
                "chores" => Chores(id),
                "onduty" => OnDuty(id),
                _ => Overview(id)
            };
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological input is malformed by definition; the patterns are linear, so this is a safety net.
            return false;
        }
    }

    /// <summary>The <see cref="ScopeKey"/>.</summary>
    public override string ToString() => ScopeKey;

    private static string ShiftsKey(int? moleculeId, int? jobTypeId, int? tabId)
    {
        var jobType = jobTypeId.HasValue ? jobTypeId.Value.ToString(CultureInfo.InvariantCulture) : "tech";
        return tabId.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"shifts:{moleculeId}:{jobType}:tab{tabId.Value}")
            : string.Create(CultureInfo.InvariantCulture, $"shifts:{moleculeId}:{jobType}");
    }

    // The pattern admits only [1-9][0-9]*, so the one failure left is overflow.
    private static bool TryParseId(string digits, out int id) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
}

/// <summary>
/// One cell of one calendar level (05 §3). TargetId: DateHeader → 0, PersonDay → the subject's user id,
/// ShiftSlot → the shift type id, DutySlot → the duty TypeValue.
/// </summary>
public sealed record CellAnchor(CalendarRef Calendar, AnnotationAnchorKind Kind, DateOnly Date, int TargetId)
{
    /// <summary>The calendar level the cell is on.</summary>
    public CalendarRef Calendar { get; } = Calendar ?? throw new ArgumentNullException(nameof(Calendar));

    /// <summary>"{ScopeKey}|{(int)Kind}|{yyyy-MM-dd}|{TargetId}" — server and storage keys only, culture-invariant
    /// (Gregorian calendar, ASCII digits) whatever the request culture.</summary>
    public string AnchorKey => string.Create(CultureInfo.InvariantCulture,
        $"{Calendar.ScopeKey}|{(int)Kind}|{Date:yyyy-MM-dd}|{TargetId}");
}
