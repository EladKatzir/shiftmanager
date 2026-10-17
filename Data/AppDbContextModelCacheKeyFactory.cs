using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace ShiftManager.Data;

/// <summary>
/// Model-cache key for <see cref="AppDbContext"/>: (context type, has a tenant resolver, design time).
///
/// EF Core builds a context's model once and caches it for the life of the process. Its default key is the
/// context type alone, which assumes every instance of a type has the same model. AppDbContext does not:
/// OnModelCreating registers most of its tenant query filters (the <c>if (_tenantResolver != null)</c> blocks)
/// only when the context was given an ITenantResolver; the CalendarDayNote filter is registered either way.
/// With the default key the first AppDbContext to build its model decided it for every later one — a context
/// without a resolver could get the resolver-only filters, which dereference its null resolver
/// (NullReferenceException on every such query), and a context with a resolver could get a model without them.
/// EF's contract for this case (IModelCustomizer.Customize): a model built from context instance data needs an
/// IModelCacheKeyFactory whose key includes that data.
///
/// The filters themselves are not part of the key's problem: EF evaluates a filter's <c>_tenantResolver</c>
/// against the context that EXECUTES the query, so every context with a resolver correctly shares one model.
/// Production only creates contexts through DI, which always supplies the resolver, so production still builds
/// one runtime model. A design-time model (built by <c>dotnet ef</c>) stays separate through
/// <c>designTime</c>, exactly as with EF's default key.
///
/// Registered through <see cref="Register"/> by <see cref="AppDbContext"/> itself (OnConfiguring), so it covers
/// every construction path, and by the AddDbContext options in Program.cs; see the constraints noted in
/// AppDbContext.OnConfiguring.
/// </summary>
internal sealed class AppDbContextModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime)
        => (context.GetType(), ((AppDbContext)context).HasTenantResolver, designTime);

    /// <summary>
    /// The one definition of this factory's registration. AppDbContext.OnConfiguring applies it to every context;
    /// Program.cs applies it to the AddDbContext options too. Applying it to options that already carry it yields
    /// EQUAL options, and that matters: the base DbContext constructor resolves EF's internal service provider from
    /// the options as passed, before OnConfiguring runs. Options that already carry the registration therefore need
    /// one internal provider; options without it need two (one before and one after OnConfiguring).
    /// </summary>
    internal static DbContextOptionsBuilder Register(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.ReplaceService<IModelCacheKeyFactory, AppDbContextModelCacheKeyFactory>();
}
