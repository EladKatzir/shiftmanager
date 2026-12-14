using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// ANN-PERF (R162): the render-side scope-and-permission cache changes no byte of a page. For the On-Call and Chores pages,
/// on rich data (Free Text on slots, person-days and date headers, notes, a duty, a staged-free live view), for readers,
/// writers and moderators, with the switch ON and OFF, the grid (<c>ExcelCalendarTable/Default.cshtml</c>, every annotation
/// layer included) and the three mode partials the page writes from the configuration (<c>_CalendarModeSelector</c>,
/// <c>_CalendarModeAssets</c>, <c>_CalendarAnnotationStyles</c>) are rendered twice through the app's real view engine: once
/// with the cache (as the application's DI builds the builders now) and once without it (the pre-ANN-PERF read path, which
/// is kept verbatim for a builder constructed without the cache). The two strings must be identical.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class AnnotationRenderCacheParityTests : IDisposable
{
    private const string GridView = "~/Pages/Shared/Components/ExcelCalendarTable/Default.cshtml";
    private static readonly string[] ModePartials =
    {
        "~/Pages/Shared/_CalendarModeSelector.cshtml",
        "~/Pages/Shared/_CalendarModeAssets.cshtml",
        "~/Pages/Shared/_CalendarAnnotationStyles.cshtml"
    };

    private readonly RazorPartialRenderer _host;
    private readonly CalendarAnnotationWorld _world = W.Create();

    public AnnotationRenderCacheParityTests(RazorPartialRenderer host) => _host = host;

    public void Dispose() => _world.Dispose();

    private async Task SeedRichAsync()
    {
        await _world.SeedPersonasAsync();
        _world.Db.OnDuties.Add(new OnDuty { UserId = W.Alice, Type = OnDutyType.Hakam, Date = W.D, CreatedBy = W.Owner });
        _world.Db.OnDuties.Add(new OnDuty { UserId = W.PEmployee, Type = OnDutyType.Lead, Date = W.D.AddDays(1), CreatedBy = W.Owner });
        await _world.Db.SaveChangesAsync();

        var service = new CalendarAnnotationService(_world.Db, new W.FixedTime(W.D));
        var onDuty = CalendarRef.OnDuty(W.Area1);
        await service.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, W.D, 0), "Backup if Noa sick", 0, W.POwner);
        await service.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DateHeader, W.D, 0), "Holiday week", 0, W.POwner);
        await service.SaveFreeTextAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, W.D.AddDays(2), 1), "Lead swap", 0, W.POnDutyManager);
        await service.CreateNoteAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DutySlot, W.D, 1), "call the base first", W.PEmployee);
        await service.CreateNoteAsync(new CellAnchor(onDuty, AnnotationAnchorKind.DateHeader, W.D.AddDays(1), 0), "drill", W.POwner);

        var chores = CalendarRef.Chores(W.Molecule1);
        await service.SaveFreeTextAsync(new CellAnchor(chores, AnnotationAnchorKind.DateHeader, W.D, 0), "Inspection", 0, W.POwner);
        await service.SaveFreeTextAsync(new CellAnchor(chores, AnnotationAnchorKind.PersonDay, W.D, W.PEmployee), "Kitchen", 0, W.POwner);
        await service.SaveFreeTextAsync(new CellAnchor(chores, AnnotationAnchorKind.PersonDay, W.D.AddDays(1), W.PLead), "Guard", 0, W.POwner);
        await service.CreateNoteAsync(new CellAnchor(chores, AnnotationAnchorKind.PersonDay, W.D, W.PEmployee), "swap?", W.PEmployee);
        await service.CreateNoteAsync(new CellAnchor(chores, AnnotationAnchorKind.DateHeader, W.D.AddDays(2), 0), "late start", W.POwner);
        _world.Db.ChangeTracker.Clear();
    }

    private async Task<string> RenderAsync(AnnotationConfig? config, ExcelCalendarTableViewModel grid)
    {
        var parts = new List<string> { await _host.RenderAsync(GridView, grid) };
        foreach (var partial in ModePartials)
            parts.Add(await _host.RenderAsync(partial, config));
        return string.Join("\n<!-- part -->\n", parts);
    }

    private async Task<string> OnCallHtmlAsync(int persona, bool switchOn, bool renderCache)
    {
        using var page = new OnCallPageKit(_world, persona, switchOn: switchOn, renderCache: renderCache);
        var (model, config) = await page.RenderAsync(areaId: W.Area1);
        return await RenderAsync(config, model.CalendarData);
    }

    private async Task<string> ChoresHtmlAsync(int persona, bool switchOn, bool renderCache)
    {
        using var page = new ChoresPageKit(_world, persona, switchOn: switchOn, renderCache: renderCache);
        var model = page.Model(W.Molecule1, W.D);
        await model.OnGetAsync();
        var config = await page.ModeConfigAsync(model);
        if (config is not null)
            model.CalendarData.AnnotationConfig = config;
        await page.InvokeGridAsync(model.CalendarData);
        return await RenderAsync(config, model.CalendarData);
    }

    public static TheoryData<int, bool> Cases()
    {
        var data = new TheoryData<int, bool>();
        foreach (var persona in new[] { W.PEmployee, W.PLead, W.PMoleculeAdmin, W.POnDutyManager, W.PAssigner, W.PTrainee, W.POwner, W.POtherMoleculeAdmin })
        {
            data.Add(persona, true);
            data.Add(persona, false);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task OnCall_TheRenderedHtml_IsByteIdentical_WithAndWithoutTheCache(int persona, bool switchOn)
    {
        await SeedRichAsync();

        var cached = await OnCallHtmlAsync(persona, switchOn, renderCache: true);
        var direct = await OnCallHtmlAsync(persona, switchOn, renderCache: false);

        cached.Should().Be(direct);
        if (switchOn && persona is W.POwner or W.POnDutyManager)
            cached.Should().Contain("Backup if Noa sick", "the rich data really reaches the grid");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Chores_TheRenderedHtml_IsByteIdentical_WithAndWithoutTheCache(int persona, bool switchOn)
    {
        await SeedRichAsync();

        var cached = await ChoresHtmlAsync(persona, switchOn, renderCache: true);
        var direct = await ChoresHtmlAsync(persona, switchOn, renderCache: false);

        cached.Should().Be(direct);
        if (switchOn && persona == W.POwner)
            cached.Should().Contain("Inspection", "the rich data really reaches the grid");
    }
    [Fact]
    public void TheApplication_GivesBothBuildersOfARequest_TheSameCache()
    {
        using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(_host.Services);
        var services = scope.ServiceProvider;
        var modeConfig = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<ICalendarModeConfigBuilder>(services);
        var grid = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<ICalendarAnnotationGridBuilder>(services);
        var cache = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<ICalendarRenderAccessCache>(services);

        static object? AccessOf(object builder) => builder.GetType()
            .GetField("_access", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(builder);

        AccessOf(modeConfig).Should().BeSameAs(cache, "the mode configuration takes the request's cache");
        AccessOf(grid).Should().BeSameAs(cache, "the grid builder takes the SAME request's cache");

        using var other = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(_host.Services);
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<ICalendarRenderAccessCache>(other.ServiceProvider)
            .Should().NotBeSameAs(cache, "scoped: one cache per request, nothing outlives it");
    }
}
