using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Helpers;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// PT-12a (O4b class): three header/scope controls printed the English slug of an organisation name in Hebrew:
/// the director's "Viewing N of M" chips (<see cref="ViewingScopeViewComponent"/>, <c>c.Name</c>), the owner's desk selector
/// (<see cref="OwnerCompanySelectorViewComponent"/>, whose duplicate-name suffix read <c>Molecule.DisplayName ?? Name</c> and so
/// never fell back to the Name when DisplayName was the empty string), and the desk switcher's group headers
/// (<see cref="ContextSwitcherViewComponent"/>: molecule and area <c>Name</c> as the header, sorted by it). Each now shows the
/// viewer's language and sorts by what it shows.
///
/// The components run for real over real SQLite; only the services around them are stubbed.
/// </summary>
public sealed class ScopeChipsLocalizedNamesTests : IDisposable
{
    private const int AreaId = 1;
    private const int MoleculeOren = 1;   // Name "Zed",  DisplayName "אורן"
    private const int MoleculeTavor = 2;  // Name "Amy",  DisplayName "תבור"
    private const int MoleculeBare = 3;   // Name "Gefen", DisplayName "" (falls back to Name)
    private const int Alpha = 1;          // "Alpha" / "תל", Oren
    private const int Beta = 2;           // "Beta" / "אב", Oren
    private const int Gamma = 3;          // "Gamma" / "גל", Tavor
    private const int SharedA = 4;        // both "כלל צוותי": one in Oren ...
    private const int SharedB = 5;        // ... one in the molecule without a DisplayName

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public ScopeChipsLocalizedNamesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = AreaId, ProjectId = 0, Name = "190", DisplayName = "אזור 190" });
        _db.Molecules.AddRange(
            new Molecule { Id = MoleculeOren, AreaId = AreaId, Name = "Zed", DisplayName = "אורן" },
            new Molecule { Id = MoleculeTavor, AreaId = AreaId, Name = "Amy", DisplayName = "תבור" },
            new Molecule { Id = MoleculeBare, AreaId = AreaId, Name = "Gefen", DisplayName = "" });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private void AddDesks(params (int Id, int MoleculeId, string Name, string NameHe)[] desks)
    {
        foreach (var d in desks)
            _db.Companies.Add(new Company { Id = d.Id, MoleculeId = d.MoleculeId, Name = d.Name, NameHe = d.NameHe });
        _db.SaveChanges();
    }

    private static ViewComponentContext Context(params Claim[] claims) => new()
    {
        ViewContext = new ViewContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test", ClaimTypes.Name, ClaimTypes.Role))
            },
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        }
    };

    private static T ModelOf<T>(IViewComponentResult result) where T : class
        => result.Should().BeOfType<ViewViewComponentResult>().Subject.ViewData!.Model.Should().BeAssignableTo<T>().Subject;

    // ---- ViewingScope (a director's "Viewing N of M companies") ----------------------------------------------

    [Fact]
    public async Task ViewingScope_ListsDesksByTheirHebrewName_SortedByIt()
    {
        AddDesks((Alpha, MoleculeOren, "Alpha", "תל"), (Beta, MoleculeOren, "Beta", "אב"));
        using var _ = new CultureScope("he-IL");
        var director = new Mock<IDirectorService>();
        director.Setup(d => d.GetDirectorCompanyIdsAsync()).ReturnsAsync(new List<int> { Alpha, Beta });
        var filter = new Mock<ICompanyFilterService>();
        filter.Setup(f => f.GetSelectedCompanyIdsAsync()).ReturnsAsync(new List<int>());
        var authz = new Mock<IAuthorizationService>();
        authz.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), "Grant:DirectorHubAccess"))
            .ReturnsAsync(AuthorizationResult.Success());
        var component = new ViewingScopeViewComponent(director.Object, filter.Object, _db, authz.Object)
        {
            ViewComponentContext = Context(new Claim(ClaimTypes.NameIdentifier, "5"))
        };

        var vm = ModelOf<ViewingScopeViewComponent.ViewingScopeVm>(await component.InvokeAsync());

        vm.Companies.Select(c => c.Name).Should().Equal(new[] { "אב", "תל" }, "the chips show NameHe and sort by it (the slug order would be Alpha, Beta)");
    }

    // ---- OwnerCompanySelector ---------------------------------------------------------------------------------

    [Fact]
    public async Task OwnerSelector_DisambiguatesSameNamedDesks_ByTheMoleculeNameWhenItHasNoDisplayName()
    {
        AddDesks((SharedA, MoleculeOren, "Shared A", "כלל צוותי"), (SharedB, MoleculeBare, "Shared B", "כלל צוותי"));
        using var _ = new CultureScope("he-IL");
        var owner = new Mock<IOwnerCompanySelectorService>();
        owner.Setup(o => o.IsOwner()).Returns(true);
        var component = new OwnerCompanySelectorViewComponent(owner.Object, _db)
        {
            ViewComponentContext = Context()
        };

        var vm = ModelOf<OwnerCompanySelectorViewModel>(await component.InvokeAsync());

        vm.Companies.Select(c => c.Name).Should().BeEquivalentTo(
            new[] { "כלל צוותי - אורן", "כלל צוותי - Gefen" },
            "a molecule with an empty DisplayName falls back to its Name, so two desks of one name are still told apart");
    }

    [Fact]
    public async Task OwnerSelector_ShowsTheHebrewDeskName_WhenNamesAreUnique()
    {
        AddDesks((Alpha, MoleculeOren, "Alpha", "תל"), (Beta, MoleculeOren, "Beta", "אב"));
        using var _ = new CultureScope("he-IL");
        var owner = new Mock<IOwnerCompanySelectorService>();
        owner.Setup(o => o.IsOwner()).Returns(true);
        var component = new OwnerCompanySelectorViewComponent(owner.Object, _db) { ViewComponentContext = Context() };

        var vm = ModelOf<OwnerCompanySelectorViewModel>(await component.InvokeAsync());

        vm.Companies.Select(c => c.Name).Should().Equal(new[] { "אב", "תל" });
    }

    // ---- ContextSwitcher (the desk switcher's group headers) ---------------------------------------------------

    private ContextSwitcherViewComponent Switcher(Action<Mock<IGrantService>>? grants = null, params Claim[] claims)
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(Alpha);
        tenant.Setup(t => t.GetDirectorSelectedMoleculeId()).Returns(MoleculeOren);
        var grantMock = new Mock<IGrantService>();
        grants?.Invoke(grantMock);
        return new ContextSwitcherViewComponent(
            Mock.Of<IStringLocalizer<SharedResources>>(), _db, tenant.Object, grantMock.Object,
            Mock.Of<ICompanyMembershipService>(), NullLogger<ContextSwitcherViewComponent>.Instance)
        {
            ViewComponentContext = Context(claims)
        };
    }

    [Fact]
    public async Task ContextSwitcher_OwnerGroupHeaders_AreTheMoleculeDisplayNames_SortedByThem()
    {
        AddDesks((Alpha, MoleculeOren, "Alpha", "תל"), (Beta, MoleculeOren, "Beta", "אב"), (Gamma, MoleculeTavor, "Gamma", "גל"));
        using var _ = new CultureScope("he-IL");
        var component = Switcher(null, new Claim(ClaimTypes.NameIdentifier, "1"), new Claim(ClaimTypes.Role, "Owner"));

        var vm = ModelOf<ContextSwitcherViewModel>(await component.InvokeAsync());

        vm.ContextGroups.Select(g => g.GroupName).Should().Equal(new[] { "אורן", "תבור" },
            "the header is the molecule's DisplayName and the groups sort by it (the slug order would be Amy, Zed)");
        vm.ContextGroups.SelectMany(g => g.Options).Select(o => o.Name).Should().BeEquivalentTo(new[] { "תל", "אב", "גל" });
    }

    [Fact]
    public async Task ContextSwitcher_DirectorOptionsAreMolecules_UnderTheAreaDisplayName()
    {
        using var _ = new CultureScope("he-IL");
        var component = Switcher(
            g => g.Setup(x => x.GetAccessibleMoleculeIdsForGrantAsync(9, "DirectorHubAccess")).ReturnsAsync(new List<int> { MoleculeOren, MoleculeTavor }),
            new Claim(ClaimTypes.NameIdentifier, "9"), new Claim(ClaimTypes.Role, "Director"));

        var vm = ModelOf<ContextSwitcherViewModel>(await component.InvokeAsync());

        vm.IsMoleculeMode.Should().BeTrue();
        vm.ContextGroups.Select(g => g.GroupName).Should().Equal(new[] { "אזור 190" }, "the group header is the area's DisplayName, not its Name");
        vm.ContextGroups.Single().Options.Select(o => o.Name).Should().Equal(new[] { "אורן", "תבור" }, "molecule options show DisplayName and sort by it");
    }
}
