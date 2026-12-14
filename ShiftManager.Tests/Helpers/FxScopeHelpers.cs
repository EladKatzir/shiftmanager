using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Services;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// FX-1: helpers shared by the data-endpoint bound tests (C41), the Overview active-desk tests (C34) and the legacy
/// hub Chores tests (C35). One place builds the real <see cref="ScopeFilterService"/> for a
/// <see cref="CalendarAnnotationWorld"/> request, so a change of its constructor touches this file only.
/// </summary>
internal static class FxScopeHelpers
{
    /// <summary>The REAL <see cref="ScopeFilterService"/> over the request's context, grant service, hierarchy service
    /// and (switcher-aware) tenant resolver.</summary>
    public static ScopeFilterService ScopeFilter(W.Caller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return new ScopeFilterService(
            new HttpContextAccessor { HttpContext = caller.Http },
            caller.Db,
            caller.Grants,
            caller.Hierarchy,
            Mock.Of<IUserPreferenceService>(),
            caller.Tenant,
            NullLogger<ScopeFilterService>.Instance);
    }

    /// <summary>Adds a role claim (Director, AreaAdmin ...) to the request's principal, as the login cookie of a
    /// Director / AreaAdmin carries it. The world's callers only carry Owner or Employee.</summary>
    public static W.Caller WithRole(this W.Caller caller, string role)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var claims = caller.Http.User.Claims.ToList();
        claims.RemoveAll(c => c.Type == ClaimTypes.Role);
        claims.Add(new Claim(ClaimTypes.Role, role));
        caller.Http.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "fx1-test"));
        return caller;
    }
}
