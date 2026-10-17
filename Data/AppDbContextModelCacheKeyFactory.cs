using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace ShiftManager.Data;

/// <summary>
/// Model-cache key for <see cref="AppDbContext"/>: (context type, has tenant query filters, design time).
///
/// EF Core builds a context's model once and caches it for the life of the process. Its default key is the
/// context type alone, which assumes every instance of a type has the same model. AppDbContext does not:
/// OnModelCreating registers the tenant query filters only when the context was given an ITenantResolver.
/// With the default key the first AppDbContext to build its model decided it for every later one — a context
/// without a resolver could get filters that dereference its null resolver (NullReferenceException on every
/// filtered query), and a context with a resolver could get a model with no tenant filters at all. EF's
/// contract for this case (IModelCustomizer.Customize): a model built from context instance data needs an
/// IModelCacheKeyFactory whose key includes that data.
///
/// The filters themselves are not part of the key's problem: EF evaluates a filter's <c>_tenantResolver</c>
/// against the context that EXECUTES the query, so every context with a resolver correctly shares one model.
/// Production only creates contexts through DI, which always supplies the resolver, so production still
/// builds and uses exactly one model.
///
/// Registered by <see cref="AppDbContext"/> itself (OnConfiguring), so it covers every construction path.
/// </summary>
internal sealed class AppDbContextModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime)
        => (context.GetType(), ((AppDbContext)context).HasTenantQueryFilters, designTime);
}
