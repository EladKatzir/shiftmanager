using System.Diagnostics.CodeAnalysis;
using System.Globalization;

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
    // The grammar (one calendar, one spelling), with Id = an ASCII digit 1-9 followed by ASCII digits 0-9 (not every
    // Unicode digit), no leading zero, within int:
    //   shifts:{Id}:{Id|tech}[:tab{Id}]  |  chores:{Id}  |  onduty:{Id}  |  overview:{Id}  — the whole string, nothing
    //   before or after (no whitespace, no trailing newline).
    // FLK-1: parsed by hand in one left-to-right pass, without a Regex. The former patterns carried a 100 ms match
    // timeout read as "malformed"; a timeout is wall time, so a thread stalled by the scheduler or a GC refused VALID
    // keys (400 INVALID_SCOPE, 404, "unparseable scope key"). This parse has no timeout and no backtracking, and any
    // input longer than the longest canonical key is refused before it is read.

    /// <summary>The longest canonical key: <c>shifts:</c> + three 10-digit ids + <c>:</c> + <c>:tab</c> = 42
    /// characters. An id of 11 digits overflows <see cref="int"/>, so nothing longer can parse.</summary>
    private const int MaxScopeKeyLength = 42;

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
    /// leading zero, ids within <see cref="int"/>. Never throws; the answer depends on the input alone (no timeout).
    /// </summary>
    public static bool TryParse([NotNullWhen(true)] string? scopeKey, [NotNullWhen(true)] out CalendarRef? calendar)
    {
        calendar = null;
        if (string.IsNullOrEmpty(scopeKey) || scopeKey.Length > MaxScopeKeyLength)
            return false;

        var rest = scopeKey.AsSpan();
        if (TrySkip(ref rest, "shifts:"))
        {
            if (!TryReadId(ref rest, out var moleculeId) || !TrySkip(ref rest, ":"))
                return false;
            int? jobTypeId = null;
            if (!TrySkip(ref rest, "tech"))
            {
                if (!TryReadId(ref rest, out var parsedJobType))
                    return false;
                jobTypeId = parsedJobType;
            }
            int? tabId = null;
            if (TrySkip(ref rest, ":tab"))
            {
                if (!TryReadId(ref rest, out var parsedTab))
                    return false;
                tabId = parsedTab;
            }
            if (!rest.IsEmpty)
                return false;
            calendar = Shifts(moleculeId, jobTypeId, tabId);
            return true;
        }

        AnnotationCalendarKind kind;
        if (TrySkip(ref rest, "chores:"))
            kind = AnnotationCalendarKind.Chores;
        else if (TrySkip(ref rest, "onduty:"))
            kind = AnnotationCalendarKind.OnDuty;
        else if (TrySkip(ref rest, "overview:"))
            kind = AnnotationCalendarKind.Overview;
        else
            return false;
        if (!TryReadId(ref rest, out var id) || !rest.IsEmpty)
            return false;
        calendar = kind switch
        {
            AnnotationCalendarKind.Chores => Chores(id),
            AnnotationCalendarKind.OnDuty => OnDuty(id),
            _ => Overview(id)
        };
        return true;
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

    /// <summary>Consumes <paramref name="literal"/> (ordinal, case-sensitive) when <paramref name="rest"/> starts with
    /// it.</summary>
    private static bool TrySkip(ref ReadOnlySpan<char> rest, string literal)
    {
        if (!rest.StartsWith(literal, StringComparison.Ordinal))
            return false;
        rest = rest[literal.Length..];
        return true;
    }

    /// <summary>Consumes one Id — an ASCII digit 1-9, then ASCII digits 0-9, as many as follow — that fits a positive
    /// <see cref="int"/>. False for no digit, a leading zero or an overflow (the caller then refuses the key).</summary>
    private static bool TryReadId(ref ReadOnlySpan<char> rest, out int id)
    {
        id = 0;
        var length = 0;
        while (length < rest.Length && rest[length] is >= '0' and <= '9')
            length++;
        if (length == 0 || rest[0] == '0')
            return false;
        if (!int.TryParse(rest[..length], NumberStyles.None, CultureInfo.InvariantCulture, out id) || id <= 0)
            return false;
        rest = rest[length..];
        return true;
    }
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
