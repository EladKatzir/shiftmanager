using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12b review I-3 (root fix): <c>GetOverridesAsync(companyId, culture)</c> read the override table through the TENANT filter
/// and cached the result for an hour under the key of the REQUESTED desk. A caller asking for desk X while the tenant was
/// another desk read an empty set and cached it for X, so for up to an hour desk X's own users lost every company override (the
/// <c>&lt;loc&gt;</c> tag helper reads the same cache). The read now names the desk explicitly (bounded to that desk), so what is
/// cached for a desk is always that desk's own overrides whichever tenant asked first. Real SQLite, one shared cache.
/// </summary>
public sealed class CompanyLocalizationOverridesCacheTests : IDisposable
{
    private const string Culture = "he-IL";
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    public CompanyLocalizationOverridesCacheTests()
    {
        _world.Db.CompanyLocalizationOverrides.Add(new CompanyLocalizationOverride
        {
            CompanyId = PersonShiftWorld.Foreign, Culture = Culture, ResourceKey = "P009_M1", OverrideValue = "בוקר של הדסק", IsActive = true
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose()
    {
        _cache.Dispose();
        _world.Dispose();
    }

    private CompanyLocalizationService Service(AppDbContext db)
        => new(db, _cache, NullLogger<CompanyLocalizationService>.Instance, Mock.Of<IAuditLogService>(), new ResxStringLocalizer());

    private ShiftType Morning() => _world.Db.ShiftTypes.AsEnumerable().Single(s => s.Id == PersonShiftWorld.Normal);

    [Fact]
    public async Task AskingForAnotherDesk_UnderTheViewersTenant_DoesNotPoisonThatDesksCache()
    {
        // 1. a viewer on desk "Own" asks for desk "Foreign" (a granted desk's contacts, a mixed-desk row)
        using (var viewer = _world.ForDesk(PersonShiftWorld.Own))
            await Service(viewer).GetOverridesAsync(PersonShiftWorld.Foreign, Culture);

        // 2. the desk's own user asks for the desk's overrides afterwards: they are all there
        using var own = _world.ForDesk(PersonShiftWorld.Foreign);
        var overrides = await Service(own).GetOverridesAsync(PersonShiftWorld.Foreign, Culture);

        overrides.Should().ContainKey("P009_M1").WhoseValue.Should().Be("בוקר של הדסק", "the desk's override was not lost to a cached empty read");
    }

    [Fact]
    public async Task TheDesksOverride_WinsInTheNameChain_AfterAnotherTenantAskedFirst()
    {
        using (var viewer = _world.ForDesk(PersonShiftWorld.Own))
            await Service(viewer).ResolveShiftTypeNameAsync(Morning(), PersonShiftWorld.Foreign, Culture);

        using var own = _world.ForDesk(PersonShiftWorld.Foreign);
        var name = await Service(own).ResolveShiftTypeNameAsync(Morning(), PersonShiftWorld.Foreign, Culture);

        name.Should().Be("בוקר של הדסק");
    }

    [Fact]
    public async Task OnlyTheNamedDesksOverrides_AreReturned()
    {
        _world.Db.CompanyLocalizationOverrides.Add(new CompanyLocalizationOverride
        {
            CompanyId = PersonShiftWorld.Own, Culture = Culture, ResourceKey = "Other_Key", OverrideValue = "ערך של דסק אחר", IsActive = true
        });
        await _world.Db.SaveChangesAsync();
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var overrides = await Service(db).GetOverridesAsync(PersonShiftWorld.Foreign, Culture);

        overrides.Keys.Should().BeEquivalentTo(new[] { "P009_M1" }, "bounded to the named desk: another desk's rows never leak in");
    }

    [Fact]
    public async Task InactiveOverrides_AreNeverReturned()
    {
        _world.Db.CompanyLocalizationOverrides.Add(new CompanyLocalizationOverride
        {
            CompanyId = PersonShiftWorld.Foreign, Culture = Culture, ResourceKey = "Old_Key", OverrideValue = "ישן", IsActive = false
        });
        await _world.Db.SaveChangesAsync();
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);

        (await Service(db).GetOverridesAsync(PersonShiftWorld.Foreign, Culture)).Keys.Should().NotContain("Old_Key");
    }
}
