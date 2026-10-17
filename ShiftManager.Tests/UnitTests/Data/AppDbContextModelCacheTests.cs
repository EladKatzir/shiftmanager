using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// Guards the AppDbContext model-cache key. <see cref="AppDbContext"/> builds two different models: WITH its
/// resolver-only tenant query filters when it is constructed with an <see cref="ITenantResolver"/>, WITHOUT them
/// when it is not (the CalendarDayNote filter is in both). EF Core caches one model per cache key for the life of
/// the process, and EF's default key is just the context type — so whichever AppDbContext built the model first
/// decided it for every later one:
///   - resolver context first  → a resolver-less context got the filters, and every filtered query threw a
///     NullReferenceException (the filter reads the EXECUTING context's null resolver);
///   - resolver-less context first → a resolver context silently lost its tenant filters.
/// Under xUnit's random collection order that made the full suite pass or fail hundreds of tests from run to run.
///
/// The tests use their OWN model cache (<c>UseMemoryCache</c>), emptied before each test, so each test decides
/// which context builds the model first, independent of whatever the rest of the test process has cached. The
/// cache is one static instance, not one per test: every distinct memory cache gives EF another internal service
/// provider for the rest of the process, and more than 20 of those throw ManyServiceProvidersCreatedWarning
/// (EF's default for that warning is Throw).
/// </summary>
public sealed class AppDbContextModelCacheTests : IDisposable
{
    private static readonly MemoryCache SharedModelCache = new(new MemoryCacheOptions());
    private static readonly string[] OnlyCompany1 = { "company-1" };
    private static readonly string[] OnlyCompany2 = { "company-2" };

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;

    public AppDbContextModelCacheTests()
    {
        // xUnit creates this class once per test, and the tests of one class never run concurrently.
        SharedModelCache.Compact(1.0);
        SharedModelCache.Count.Should().Be(0,
            "precondition: no model from an earlier test may remain, or the test cannot choose who builds first");

        // Foreign Keys=False: the seeded announcements reference a CreatedBy user that is not seeded.
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .UseMemoryCache(SharedModelCache)
            .Options;
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task ContextWithoutResolver_AfterAResolverContextBuiltTheModel_QueriesWithoutTenantFilter()
    {
        using (var withResolver = new AppDbContext(_options, Tenant(1)))
        {
            // EnsureCreated builds and caches the model FIRST, from a context that has a resolver.
            SeedOneAnnouncementPerCompany(withResolver);
            withResolver.Model.FindEntityType(typeof(Announcement))!.GetQueryFilter().Should().NotBeNull(
                "a context with a resolver registers the tenant filters");
        }

        using var withoutResolver = new AppDbContext(_options);
        withoutResolver.GetService<IMemoryCache>().Should().BeSameAs(SharedModelCache,
            "precondition: both contexts must share one model cache, or this test proves nothing");

        (await withoutResolver.Announcements.CountAsync()).Should().Be(2,
            "a context without a resolver has no tenant filters, so it sees every company's rows");
        withoutResolver.Model.FindEntityType(typeof(Announcement))!.GetQueryFilter().Should().BeNull(
            "a context without a resolver must not be handed the model that a resolver context built");
    }

    [Fact]
    public async Task ContextWithResolver_AfterAResolverlessContextBuiltTheModel_StillAppliesTenantFilter()
    {
        using (var withoutResolver = new AppDbContext(_options))
        {
            // EnsureCreated builds and caches the model FIRST, from a context without a resolver.
            SeedOneAnnouncementPerCompany(withoutResolver);
        }

        using var withResolver = new AppDbContext(_options, Tenant(1));
        withResolver.GetService<IMemoryCache>().Should().BeSameAs(SharedModelCache,
            "precondition: both contexts must share one model cache, or this test proves nothing");

        var titles = await withResolver.Announcements.Select(a => a.Title).ToListAsync();
        titles.Should().Equal(OnlyCompany1,
            "a context with a resolver must keep its tenant filter even when a resolver-less context built a model first");
    }

    [Fact]
    public async Task ContextsWithResolvers_ShareOneModel_AndEachFiltersByItsOwnResolver()
    {
        using (var seeder = new AppDbContext(_options, Tenant(1)))
        {
            SeedOneAnnouncementPerCompany(seeder);
        }

        using var company1 = new AppDbContext(_options, Tenant(1));
        using var company2 = new AppDbContext(_options, Tenant(2));

        // Production only ever creates contexts WITH a resolver (DI), so it must keep one cached runtime model ...
        company2.Model.Should().BeSameAs(company1.Model,
            "contexts that all have a resolver must share one cached model, not rebuild it per context");
        // ... and that one shared model's filters read the resolver of the context that EXECUTES the query.
        (await company1.Announcements.Select(a => a.Title).ToListAsync()).Should().Equal(OnlyCompany1);
        (await company2.Announcements.Select(a => a.Title).ToListAsync()).Should().Equal(OnlyCompany2);
    }

    private static ITenantResolver Tenant(int companyId)
    {
        var resolver = new Mock<ITenantResolver>();
        resolver.Setup(r => r.GetCurrentTenantId()).Returns(companyId);
        resolver.Setup(r => r.HasTenant()).Returns(true);
        return resolver.Object;
    }

    private static void SeedOneAnnouncementPerCompany(AppDbContext db)
    {
        db.Database.EnsureCreated();
        db.Announcements.AddRange(
            new Announcement { CompanyId = 1, Title = "company-1", Content = "x", CreatedBy = 1, CreatedAt = DateTime.UtcNow },
            new Announcement { CompanyId = 2, Title = "company-2", Content = "x", CreatedBy = 1, CreatedAt = DateTime.UtcNow });
        db.SaveChanges();
    }
}
