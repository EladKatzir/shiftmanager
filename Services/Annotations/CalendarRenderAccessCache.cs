namespace ShiftManager.Services.Annotations;

/// <summary>
/// ANN-PERF (R162): ONE scope resolution and ONE permission evaluation per (calendar level, viewer) per request, shared by
/// the two readers of a calendar page render.
///
/// With FF_CALENDAR_ANNOTATIONS on, a calendar page asks the same two questions twice for the same calendar and the same
/// viewer: the page's mode configuration (<see cref="CalendarModeConfigBuilder"/>, the first thing the view does) and then the
/// grid component (<see cref="CalendarAnnotationGridBuilder"/>) each called <see cref="ICalendarScopeResolver.ResolveAsync"/>
/// and <see cref="ICalendarAnnotationAuthorizer.GetPermissionsAsync"/>. Each pair costs 15-27 SQL commands (the active desk,
/// the calendar lookup, the per-kind viewability and every grant lookup of the level), so the second pair was pure repetition
/// (measured: On-Call +38 and Chores +36 commands per request with the switch on).
///
/// Now both builders ask this cache: the first asker runs the resolver and the authorizer exactly as before, the second gets
/// the same answer from memory. It holds no authority of its own and changes no rule: the answers are the resolver's and the
/// authorizer's, computed by them with the same arguments.
///
/// <para><b>What it is for, and what it is not.</b> It serves the READ side of a page render only: the views and view
/// components that build the mode configuration and the grid. No endpoint uses it (GET CellFragment does its own
/// authorization and uses only the grid builder's static helpers). Endpoint authorization (<see cref="ICalendarAnnotationAuthorizer.AuthorizeWriteAsync"/>,
/// the staging service, the notify filter, the hub) keeps calling the resolver and the authorizer directly. It is scoped like
/// the request's <c>AppDbContext</c>, so nothing outlives the request: a grant change is seen by the next request.</para>
/// </summary>
public interface ICalendarRenderAccessCache
{
    /// <summary><see cref="ICalendarScopeResolver.ResolveAsync"/>(<paramref name="scopeKey"/>, <paramref name="userId"/>),
    /// at most once per (scope key, viewer) per request. The same <see cref="CalendarContext"/> instance is returned to every
    /// asker.</summary>
    Task<CalendarContext> ResolveAsync(string scopeKey, int userId);

    /// <summary><see cref="ICalendarAnnotationAuthorizer.GetPermissionsAsync"/>(<paramref name="context"/>,
    /// <paramref name="userId"/>), at most once per (context instance, viewer) per request. A context this cache did not
    /// hand out is evaluated on its own (keyed by its instance), never matched by value.</summary>
    Task<CalendarAnnotationPermissions> GetPermissionsAsync(CalendarContext context, int userId);
}

/// <inheritdoc cref="ICalendarRenderAccessCache"/>
public sealed class CalendarRenderAccessCache : ICalendarRenderAccessCache
{
    private readonly ICalendarScopeResolver _resolver;
    private readonly ICalendarAnnotationAuthorizer _authorizer;
    private readonly Dictionary<(string ScopeKey, int UserId), CalendarContext> _contexts = new();
    private readonly Dictionary<(CalendarContext Context, int UserId), CalendarAnnotationPermissions> _permissions =
        new(new ContextKeyComparer());

    public CalendarRenderAccessCache(ICalendarScopeResolver resolver, ICalendarAnnotationAuthorizer authorizer)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _authorizer = authorizer ?? throw new ArgumentNullException(nameof(authorizer));
    }

    /// <inheritdoc/>
    public async Task<CalendarContext> ResolveAsync(string scopeKey, int userId)
    {
        ArgumentNullException.ThrowIfNull(scopeKey);
        if (_contexts.TryGetValue((scopeKey, userId), out var known))
            return known;

        var context = await _resolver.ResolveAsync(scopeKey, userId);
        _contexts[(scopeKey, userId)] = context;
        return context;
    }

    /// <inheritdoc/>
    public async Task<CalendarAnnotationPermissions> GetPermissionsAsync(CalendarContext context, int userId)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_permissions.TryGetValue((context, userId), out var known))
            return known;

        var permissions = await _authorizer.GetPermissionsAsync(context, userId);
        _permissions[(context, userId)] = permissions;
        return permissions;
    }

    /// <summary>The context by instance (reference), the viewer by value.</summary>
    private sealed class ContextKeyComparer : IEqualityComparer<(CalendarContext Context, int UserId)>
    {
        public bool Equals((CalendarContext Context, int UserId) x, (CalendarContext Context, int UserId) y) =>
            ReferenceEquals(x.Context, y.Context) && x.UserId == y.UserId;

        public int GetHashCode((CalendarContext Context, int UserId) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Context), obj.UserId);
    }
}
