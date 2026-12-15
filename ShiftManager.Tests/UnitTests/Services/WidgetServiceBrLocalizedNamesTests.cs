using FluentAssertions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12b (O4e): the BR / "company on call" widget labelled a contact "{NameEn ?? Key} - {desk}"; the shift-type part now
/// comes from the company-localization chain in the viewer's language, for the desk the widget is built for.
/// Real SQLite and the real resolver (the widget reads with IgnoreQueryFilters).
/// </summary>
public sealed class WidgetServiceBrLocalizedNamesTests : IDisposable
{
    private const int BrType = 302;
    private static readonly DateTime Date = PersonShiftWorld.Day(2).ToDateTime(TimeOnly.MinValue);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public WidgetServiceBrLocalizedNamesTests()
    {
        _world.Db.ShiftTypes.Add(new ShiftType
        {
            Id = BrType, Key = "BR_ONCALL", NameEn = "BR on call", NameHe = "כונן בר",
            Scope = ShiftScope.Molecule, MoleculeId = ShiftAssignScopeWorld.Molecule1, JobTypeId = ShiftAssignScopeWorld.Alhut,
            Start = new TimeOnly(0, 0), End = new TimeOnly(23, 59)
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        _world.Add(BrType, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
    }

    public void Dispose() => _world.Dispose();

    private static WidgetService Service(AppDbContext db, ICompanyLocalizationService names, int? viewerDesk = null)
        => new(db, Mock.Of<IGrantService>(), Mock.Of<IStoreService>(), Mock.Of<IQuickInfoConfigService>(), names,
            new PersonShiftWorld.PinnedDeskTenant(viewerDesk ?? PersonShiftWorld.Own));

    [Fact]
    public async Task Role_InHebrew_NamesTheShiftInHebrew()
    {
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var contact = (await Service(db, ResxStringLocalizer.RealResolver(db)).GetCompanyOnCallAsync(PersonShiftWorld.Own, Date)).Single();

        contact.Role.Should().StartWith("כונן בר - ");
    }

    [Fact]
    public async Task Role_InEnglish_NamesTheShiftInEnglish()
    {
        using var en = UiCulture.Set("en-US");
        using var db = _world.ForDesk(PersonShiftWorld.Own);

        var contact = (await Service(db, ResxStringLocalizer.RealResolver(db)).GetCompanyOnCallAsync(PersonShiftWorld.Own, Date)).Single();

        contact.Role.Should().StartWith("BR on call - ");
    }

    [Fact]
    public async Task Role_IsResolvedForTheViewersDesk_NotForTheDeskWhoseContactsAreListed()
    {
        // Review I-3: a granted desk's contacts are listed for a viewer on ANOTHER desk. The names are resolved for the VIEWER's desk
        // (the tenant the override table is read for); asking with the listed desk used to poison that desk's override cache.
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Foreign);
        var resolver = new ShiftNameResolverDouble();

        await Service(db, resolver.Object, viewerDesk: PersonShiftWorld.Foreign).GetCompanyOnCallAsync(PersonShiftWorld.Own, Date);

        resolver.Calls.Should().ContainSingle().Which.Should().Be(new ShiftNameResolverDouble.Call("BR_ONCALL", PersonShiftWorld.Foreign, "he-IL"));
    }

    [Fact]
    public async Task Role_ForTheViewersOwnDesk_IsResolvedForThatDesk()
    {
        using var he = UiCulture.Set("he-IL");
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        var resolver = new ShiftNameResolverDouble();

        await Service(db, resolver.Object).GetCompanyOnCallAsync(PersonShiftWorld.Own, Date);

        resolver.Calls.Should().ContainSingle().Which.Should().Be(new ShiftNameResolverDouble.Call("BR_ONCALL", PersonShiftWorld.Own, "he-IL"));
    }
}
