using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Hubs;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using ChoresModel = ShiftManager.Pages.Calendar.ChoresModel;
using QuickAddTextEntryModel = ShiftManager.Pages.Api.Calendar.QuickAddTextEntryModel;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// CH-01 (behind FF_CALENDAR_ANNOTATIONS): the annotation layer on the Chores calendar.
/// <list type="bullet">
/// <item>the page names the calendar <c>chores:{m}</c> of the ACTIVE desk's molecule, so a switched member gets a
/// calendar the scope resolver lets them view (before: <c>chores:{home}</c>, refused);</item>
/// <item>the page's own rows carry PersonDay anchors whose write flag is the authorizer's: the caller's own row, or
/// every row for an AssignChores holder; the date header only for the assigner;</item>
/// <item>the Overview-note chips (a desk-scoped projection) follow the active desk with the switch on and the login
/// claim with it off (today's rule, unchanged);</item>
/// <item><c>POST /Api/Calendar/QuickAddTextEntry</c> answers 400 <c>LEGACY_WRITE_DISABLED</c> with the switch on and
/// writes nothing; with it off it creates the entry as before.</item>
/// </list>
/// Real SQLite (<see cref="CalendarAnnotationWorld"/>), real resolver / authorizer / validator / grant service.
/// </summary>
public sealed class ChoresAnnotationTests : IDisposable
{
    private static readonly DateOnly Tomorrow = DateOnly.FromDateTime(DateTime.Today.AddDays(1));

    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    // ---- the page's calendar ----------------------------------------------------------------------------------------------

    // Not an async method: the fixture's authorizer binds the process-wide HttpContextAccessor to the caller's request, and
    // a binding made inside an async method is undone when it returns (the caller's active desk would then read 0).
    private static Task<AnnotationConfig?> ModeConfigAsync(W.Caller caller, ChoresModel model, bool switchOn = true)
    {
        var preferences = new Mock<ICalendarModePreferenceService>();
        preferences.Setup(p => p.GetAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(CalendarInteractionMode.Regular);
        var builder = new CalendarModeConfigBuilder(new ChoresPageHarness.FixedSwitch(switchOn), W.Resolver(caller),
            W.Authorizer(caller), W.Validator(caller.Db), preferences.Object, caller.Db, new W.FixedTime(W.D));
        // Exactly the call of Chores.cshtml.
        return builder.ForChoresAsync(caller.Http.User, model.MoleculeId, model.CanWriteNote, model.CanEdit, model.ActiveDraftId);
    }

    private static async Task<ChoresModel> OpenAsync(W.Caller caller, bool switchOn = true, int? asksFor = null)
    {
        var model = ChoresPageHarness.Model(caller, switchOn);
        model.MoleculeId = asksFor;
        (await model.OnGetAsync()).Should().BeOfType<PageResult>();
        return model;
    }

    [Fact]
    public async Task ASwitchedMember_GetsTheAnnotationCalendarOfTheActiveDesksMolecule_WhichTheyMayView()
    {
        using var caller = _world.As(W.MultiDesk, switchedDesk: W.Desk7);
        var model = await OpenAsync(caller);

        var config = await ModeConfigAsync(caller, model);

        config!.ScopeKey.Should().Be($"chores:{W.Molecule7NoJobTypes}",
            "the page and the scope resolver agree on the caller's own molecule (the active desk's)");
        config.CalendarKey.Should().Be($"chores:{W.Molecule7NoJobTypes}");
        (await W.Resolver(caller).ResolveAsync(config.ScopeKey, caller.UserId))!.CanView.Should().BeTrue();
    }

    [Fact]
    public async Task WithTheSwitchOff_ThePageHasNoModeConfiguration()
    {
        using var caller = _world.As(W.Employee);
        var model = await OpenAsync(caller, switchOn: false);

        (await ModeConfigAsync(caller, model, switchOn: false)).Should().BeNull();
    }

    // ---- who may write which row --------------------------------------------------------------------------------------------

    private async Task<CalendarAnnotationGrid?> GridAsync(W.Caller caller, ChoresModel model)
    {
        model.CalendarData.AnnotationConfig = (await ModeConfigAsync(caller, model))!;
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(W.D)), new W.FixedTime(W.D));
        // The page names its row-order and column-width contexts, so the component asks both services: nothing stored.
        var rowOrder = new Mock<ICalendarRowOrderService>();
        rowOrder.Setup(s => s.GetOrderMapAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync(new Dictionary<(string GroupId, string RowId), int>());
        var widths = new Mock<ICalendarColumnWidthService>();
        widths.Setup(s => s.GetWidthMapAsync(It.IsAny<int>(), It.IsAny<string>())).ReturnsAsync(new Dictionary<string, int>());
        var component = new ExcelCalendarTableViewComponent(rowOrder.Object, widths.Object,
            new ChoresPageHarness.FixedSwitch(true), builder)
        {
            ViewEngine = Mock.Of<Microsoft.AspNetCore.Mvc.ViewEngines.ICompositeViewEngine>(),
            ViewComponentContext = new ViewComponentContext
            {
                ViewContext = new ViewContext
                {
                    HttpContext = caller.Http,
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                }
            }
        };
        await component.InvokeAsync(model.CalendarData);
        return model.CalendarData.Annotations;
    }

    [Fact]
    public async Task AnEmployee_MayWriteTheirOwnRow_NotAColleagues_NorTheDateHeader()
    {
        await _world.SeedPersonasAsync();
        using var caller = _world.As(W.PEmployee);
        var model = await OpenAsync(caller);
        model.CanEdit.Should().BeFalse();

        var grid = await GridAsync(caller, model);

        grid.Should().NotBeNull();
        grid!.Row($"user-{W.PEmployee}")!.Value.Should().Be(
            new AnnotationRowAnchor(AnnotationAnchorKind.PersonDay, W.PEmployee, true), "the caller's own row: the editor");
        grid.Row($"user-{W.PLead}")!.Value.Should().Be(
            new AnnotationRowAnchor(AnnotationAnchorKind.PersonDay, W.PLead, false), "a colleague's row: Add note");
        grid.HeaderWritable.Should().BeFalse();
        grid.HasWritableRow.Should().BeTrue();
    }

    [Fact]
    public async Task AnAssigner_MayWriteEveryRow_AndTheDateHeader()
    {
        await _world.SeedPersonasAsync();
        using var caller = _world.As(W.PAssigner); // the Assigner template: AssignChores area-wide
        var model = await OpenAsync(caller);
        model.CanEdit.Should().BeTrue();

        var grid = await GridAsync(caller, model);

        model.CalendarData.Rows.Should().NotBeEmpty();
        foreach (var row in model.CalendarData.Rows)
            grid!.Row(row.Id)!.Value.Writable.Should().BeTrue($"an assigner writes every row ({row.Id})");
        grid!.HeaderWritable.Should().BeTrue();
    }

    [Fact]
    public async Task TheAnnotationsOfTheRows_AreLoadedForThePagesCalendar()
    {
        await _world.SeedPersonasAsync();
        var chores = CalendarRef.Chores(W.Molecule1);
        var service = new CalendarAnnotationService(_world.Db, new W.FixedTime(W.D));
        await service.SaveFreeTextAsync(new CellAnchor(chores, AnnotationAnchorKind.PersonDay, W.D, W.PLead),
            "Meeting until 16:00", 0, W.PLead);
        using var caller = _world.As(W.PEmployee);
        var model = await OpenAsync(caller);

        var grid = await GridAsync(caller, model);

        grid!.Cell(AnnotationAnchorKind.PersonDay, W.D, W.PLead)!.Preview.Should().Be("Meeting until 16:00");
        grid.Cell(AnnotationAnchorKind.PersonDay, W.D, W.PEmployee).Should().BeNull();
    }

    // ---- the Overview-note chips (desk-scoped projection) ----------------------------------------------------------------------

    private void SeedOverviewNotes()
    {
        // Two desks wrote an Overview note about the same person and day; a viewer sees their own desk's only.
        _world.Db.CalendarTextEntries.AddRange(
            new CalendarTextEntry { UserId = W.Dan, Date = W.D, Text = "note of desk 1", CompanyId = W.Desk1, CreatedByUserId = W.Owner, EntryType = CalendarTextEntryType.OverviewNote },
            new CalendarTextEntry { UserId = W.Dan, Date = W.D, Text = "note of desk 3", CompanyId = W.Desk3, CreatedByUserId = W.Owner, EntryType = CalendarTextEntryType.OverviewNote });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private static string[] OverviewChips(ChoresModel model, int userId) =>
        model.CalendarData.Rows.Where(r => r.Id == $"user-{userId}")
            .SelectMany(r => r.Cells[W.D].Assignments).Where(a => a.Role == "overview-note").Select(a => a.Name).Distinct().ToArray();

    [Theory]
    [InlineData(true, "note of desk 3")]   // switch on: the active desk (Desk3)
    [InlineData(false, "note of desk 1")]  // switch off: the login claim's desk, as today
    public async Task OverviewNoteChips_FollowTheActiveDesk_OnlyWithTheSwitchOn(bool switchOn, string expected)
    {
        await _world.SeedPersonasAsync();
        SeedOverviewNotes();
        using var caller = _world.As(W.PMil, switchedDesk: W.Desk3);

        var model = await OpenAsync(caller, switchOn);

        model.MoleculeId.Should().Be(W.Molecule2);
        OverviewChips(model, W.Dan).Should().Equal(expected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OverviewNoteChips_OfACallerWhoDidNotSwitch_AreTheHomeDesks(bool switchOn)
    {
        await _world.SeedPersonasAsync();
        SeedOverviewNotes();
        _world.Grant(W.PEmployee, "ViewChores", moleculeId: W.Molecule2);
        using var caller = _world.As(W.PEmployee);

        var model = await OpenAsync(caller, switchOn, asksFor: W.Molecule2);

        model.MoleculeId.Should().Be(W.Molecule2);
        OverviewChips(model, W.Dan).Should().Equal("note of desk 1");
    }

    // ---- the legacy create endpoint ------------------------------------------------------------------------------------------

    private static QuickAddTextEntryModel Endpoint(W.Caller caller, bool? switchOn, string body)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var services = new ServiceCollection();
        services.AddSingleton<ICalendarTextEntryService>(new CalendarTextEntryService(caller.Db));
        services.AddSingleton(Mock.Of<IAuditLogService>());
        services.AddSingleton<IGrantService>(caller.Grants);
        services.AddSingleton(Mock.Of<ICalendarNotificationService>());
        services.AddSingleton(Mock.Of<INotificationService>());
        services.AddSingleton(caller.Db);
        services.AddSingleton<ILogger<QuickAddTextEntryModel>>(NullLogger<QuickAddTextEntryModel>.Instance);
        services.AddSingleton(localizer.Object);
        // null = a container without the switch service (the endpoint then behaves as it always did).
        if (switchOn is bool on)
            services.AddSingleton<IAnnotationFeature>(new ChoresPageHarness.FixedSwitch(on));
        var model = ActivatorUtilities.CreateInstance<QuickAddTextEntryModel>(services.BuildServiceProvider());

        var http = new DefaultHttpContext { User = caller.Http.User };
        http.Request.Method = "POST";
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        model.PageContext = new PageContext { HttpContext = http };
        return model;
    }

    private static string Body(int userId, string text = "Meeting until 16:00") => JsonSerializer.Serialize(new
    {
        userId, date = Tomorrow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), text
    });

    private int Entries()
    {
        _world.Db.ChangeTracker.Clear();
        // SECURITY-AUDITED: SAFE - test assertion; counts every row whatever the tenant filter.
        return _world.Db.CalendarTextEntries.IgnoreQueryFilters().Count();
    }

    [Fact]
    public async Task WithTheSwitchOn_TheLegacyCreate_Is400LegacyWriteDisabled_AndWritesNothing()
    {
        await _world.SeedPersonasAsync();
        using var caller = _world.As(W.PEmployee);

        var result = await Endpoint(caller, switchOn: true, Body(W.PEmployee)).OnPostAsync();

        var json = result.Should().BeOfType<JsonResult>().Subject;
        json.StatusCode.Should().Be(400);
        var payload = JsonSerializer.SerializeToElement(json.Value);
        payload.GetProperty("success").GetBoolean().Should().BeFalse();
        payload.GetProperty("error").GetString().Should().Be("LEGACY_WRITE_DISABLED");
        payload.GetProperty("message").GetString().Should().Be("LegacyWrite_Disabled", "the localized reload message");
        Entries().Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{\"userId\":0}")]
    public async Task WithTheSwitchOn_TheGateAnswersBeforeTheBodyIsLookedAt(string body)
    {
        await _world.SeedPersonasAsync();
        using var caller = _world.As(W.PEmployee);

        var result = await Endpoint(caller, switchOn: true, body).OnPostAsync();

        var json = result.Should().BeOfType<JsonResult>().Subject;
        json.StatusCode.Should().Be(400);
        JsonSerializer.SerializeToElement(json.Value).GetProperty("error").GetString().Should().Be("LEGACY_WRITE_DISABLED");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task WithTheSwitchOff_TheLegacyCreate_WritesTheEntry_AsBefore(bool? switchOn)
    {
        await _world.SeedPersonasAsync();
        using var caller = _world.As(W.PEmployee);

        var result = await Endpoint(caller, switchOn, Body(W.PEmployee)).OnPostAsync();

        var json = result.Should().BeOfType<JsonResult>().Subject;
        json.StatusCode.Should().BeNull();
        JsonSerializer.SerializeToElement(json.Value).GetProperty("success").GetBoolean().Should().BeTrue();
        Entries().Should().Be(1);
    }

    [Theory]
    [InlineData("SharedResources.resx")]
    [InlineData("SharedResources.he-IL.resx")]
    public void TheReloadMessage_ExistsInBothLanguages_Once(string file)
    {
        var doc = XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file));
        var values = doc.Root!.Elements("data").Where(d => (string?)d.Attribute("name") == "LegacyWrite_Disabled")
            .Select(d => (string?)d.Element("value")).ToList();

        values.Should().ContainSingle().Which.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TheReloadMessage_IsTranslated()
    {
        static string Value(string file) => XDocument.Parse(CssTestHelpers.ReadRepoFile("Resources", file)).Root!.Elements("data")
            .Where(d => (string?)d.Attribute("name") == "LegacyWrite_Disabled").Select(d => (string?)d.Element("value")).FirstOrDefault() ?? "";

        Value("SharedResources.he-IL.resx").Should().NotBe(Value("SharedResources.resx")).And.MatchRegex("[֐-׿]");
    }
}
