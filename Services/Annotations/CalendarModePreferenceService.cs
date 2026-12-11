using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models.Annotations;

namespace ShiftManager.Services.Annotations;

/// <summary>
/// <see cref="ICalendarModePreferenceService"/>: one <see cref="UserCalendarModePreference"/> row per (user, calendar
/// key), written as an upsert whose last write wins — a preference needs no versioning or conflict handling.
/// <para>
/// What a key is and what a calendar offers is decided by the static members, so the Mode endpoint and the service
/// cannot disagree: <see cref="NormalizeKey"/> (a scope key collapses to its CalendarKey, PDR-13; <c>team:{desk}</c> is
/// kept), <see cref="IsModeAvailable"/> (every annotation calendar offers all three modes; Team offers Regular and
/// Quick Entry only) and the wire names of 05 §6 (<see cref="ToWireName"/>, <see cref="TryParseWireName"/>). Whether a
/// mode is usable right now — Free Text needs a writable anchor, Quick Entry a fine pointer — is a per-render
/// "effective mode" (UI-01): the stored mode is never rewritten to match it, so a revoked right or a phone does not
/// lose the user's choice.
/// </para>
/// </summary>
public sealed class CalendarModePreferenceService : ICalendarModePreferenceService
{
    private const string TeamPrefix = "team:";

    // "regular" | "quickEntry" | "freeText": the names a camelCase JsonStringEnumConverter writes, derived from the
    // enum so they follow it. Matched exactly (ordinal, no numbers): one spelling per mode.
    private static readonly (CalendarInteractionMode Mode, string Wire)[] WireNames = Enum
        .GetValues<CalendarInteractionMode>()
        .Select(mode => (mode, JsonNamingPolicy.CamelCase.ConvertName(mode.ToString())))
        .ToArray();

    private readonly AppDbContext _db;
    private readonly TimeProvider _time;

    public CalendarModePreferenceService(AppDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    /// <inheritdoc/>
    public async Task<CalendarInteractionMode> GetAsync(int userId, string calendarKey)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        var key = NormalizeKey(calendarKey);

        var stored = await _db.UserCalendarModePreferences
            .AsNoTracking()
            .Where(p => p.UserId == userId && p.CalendarKey == key)
            .Select(p => (CalendarInteractionMode?)p.Mode)
            .FirstOrDefaultAsync();

        // Only Set writes, and it only writes available modes; a row that says otherwise (edited by hand, or written
        // by a build that offered more) reads as the default instead of reaching a page as a mode it cannot show.
        return stored is { } mode && IsModeAvailable(key, mode) ? mode : CalendarInteractionMode.Regular;
    }

    /// <inheritdoc/>
    public async Task SetAsync(int userId, string calendarKey, CalendarInteractionMode mode)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        var key = NormalizeKey(calendarKey);
        if (!IsModeAvailable(key, mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode,
                "The mode is not defined, or the calendar does not offer it (Team offers Regular and Quick Entry only).");
        }

        var now = _time.GetUtcNow().UtcDateTime;
        if (await UpdateAsync(userId, key, mode, now) > 0)
            return;

        var row = new UserCalendarModePreference { UserId = userId, CalendarKey = key, Mode = mode, UpdatedAt = now };
        _db.UserCalendarModePreferences.Add(row);
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Another request of the same user inserted the row between the update above and this insert, so the
            // unique index (UserId, CalendarKey) refused ours: this write is the later one and takes over the row.
            // Detach only this row — the caller's other tracked entities stay as they are. Any other reason for the
            // failure leaves no row to update, so the original exception surfaces.
            _db.Entry(row).State = EntityState.Detached;
            if (await UpdateAsync(userId, key, mode, now) == 0)
                throw;
        }
    }

    /// <summary>
    /// The stored form of a scope key or a Team key: a Shifts scope with a tab collapses to its calendar
    /// (<c>shifts:1:1:tab2</c> → <c>shifts:1:1</c>, <see cref="CalendarRef.CalendarKey"/>, PDR-13), every other scope
    /// key and <c>team:{desk}</c> stay as they are.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="scopeOrKey"/> is neither (strict spelling, see
    /// <see cref="CalendarRef.TryParse"/>).</exception>
    public static string NormalizeKey(string scopeOrKey) =>
        TryNormalizeKey(scopeOrKey, out var calendarKey)
            ? calendarKey
            : throw new ArgumentException("Not a calendar scope key or a team key.", nameof(scopeOrKey));

    /// <summary><see cref="NormalizeKey"/> that reports a malformed key as false instead of throwing.</summary>
    public static bool TryNormalizeKey(string? scopeOrKey, [NotNullWhen(true)] out string? calendarKey)
    {
        calendarKey = null;
        if (string.IsNullOrEmpty(scopeOrKey))
            return false;
        if (TryParseTeamKey(scopeOrKey, out _))
        {
            calendarKey = scopeOrKey;
            return true;
        }
        if (CalendarRef.TryParse(scopeOrKey, out var calendar))
        {
            calendarKey = calendar.CalendarKey;
            return true;
        }
        return false;
    }

    /// <summary>True for the mode-only key of the Team page, <c>team:{desk}</c> (ASCII digits, no leading zero).</summary>
    public static bool IsTeamKey(string? calendarKey) => TryParseTeamKey(calendarKey, out _);

    /// <summary>Reads the desk of a <c>team:{desk}</c> key; false for anything else, including a desk id that is not a
    /// positive <see cref="int"/>.</summary>
    public static bool TryParseTeamKey(string? calendarKey, out int deskId)
    {
        deskId = 0;
        if (calendarKey is null || !calendarKey.StartsWith(TeamPrefix, StringComparison.Ordinal))
            return false;
        var digits = calendarKey.AsSpan(TeamPrefix.Length);
        // ASCII digits only and no leading zero: one desk, one spelling (like CalendarRef.TryParse).
        if (digits.IsEmpty || digits[0] is < '1' or > '9')
            return false;
        foreach (var c in digits)
        {
            if (c is < '0' or > '9')
                return false;
        }
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out deskId) && deskId > 0;
    }

    /// <summary>
    /// Whether the calendar of <paramref name="scopeOrKey"/> offers <paramref name="mode"/>: any defined mode on an
    /// annotation calendar, Regular and Quick Entry on Team (Team has no annotation scope, so no Free Text). False for
    /// an undefined mode or a malformed key.
    /// </summary>
    public static bool IsModeAvailable(string scopeOrKey, CalendarInteractionMode mode)
    {
        if (!Enum.IsDefined(mode) || !TryNormalizeKey(scopeOrKey, out var calendarKey))
            return false;
        return mode != CalendarInteractionMode.FreeText || !IsTeamKey(calendarKey);
    }

    /// <summary>The wire name of <paramref name="mode"/> (05 §6): <c>regular</c>, <c>quickEntry</c> or <c>freeText</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> is not a defined mode.</exception>
    public static string ToWireName(CalendarInteractionMode mode)
    {
        foreach (var (candidate, wire) in WireNames)
        {
            if (candidate == mode)
                return wire;
        }
        throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a defined interaction mode.");
    }

    /// <summary>Reads a wire name exactly: no other case, no number, no surrounding space.</summary>
    public static bool TryParseWireName(string? wire, out CalendarInteractionMode mode)
    {
        foreach (var (candidate, name) in WireNames)
        {
            if (string.Equals(wire, name, StringComparison.Ordinal))
            {
                mode = candidate;
                return true;
            }
        }
        mode = default;
        return false;
    }

    // ExecuteUpdate writes through to the row without loading it (and without touching the change tracker), so the
    // outcome is the same whether or not the caller's context ever read it.
    private Task<int> UpdateAsync(int userId, string key, CalendarInteractionMode mode, DateTime now) =>
        _db.UserCalendarModePreferences
            .Where(p => p.UserId == userId && p.CalendarKey == key)
            .ExecuteUpdateAsync(set => set
                .SetProperty(p => p.Mode, mode)
                .SetProperty(p => p.UpdatedAt, now));
}
