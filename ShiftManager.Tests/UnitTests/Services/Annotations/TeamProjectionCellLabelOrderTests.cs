using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// SEC-1 fix round 1 (review I-1, m3): ORDER in <see cref="CellLabelService"/>. For a person row of a Team projection the gate
/// (<see cref="ITeamProjectionRoster"/>) comes FIRST: a person the Team page does not list costs the same as an id that does not
/// exist, so the anchor validator (which runs a subject and a roster query for an inactive or job-type-less member and stops
/// early for an unknown one) is never asked, and a Team-only viewer cannot time the ids of a desk. The validator is a STRICT
/// mock forwarding to the real one: a call is recorded, and a call that should not happen is a failure.
/// </summary>
public sealed class TeamProjectionCellLabelOrderTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;   // active desk Desk2: Desk1 is a Team projection
    private const int DeskMember = W.PEmployee;            // Desk1's own viewer
    private const int Nobody = 987654;
    private const string Unavailable = "CellNotes_RowUnavailable";

    private W _world = null!;
    private readonly Mock<ICompanyLocalizationService> _names = new();

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private static Mock<IStringLocalizer<SharedResources>> Localizer()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        return localizer;
    }

    private async Task<(CellLabels Labels, Mock<ICalendarAnchorValidator> Validator)> LabelsAsync(int viewer, int target)
    {
        var anchor = H.Person(H.OverviewDesk1, target);
        using var caller = _world.As(viewer);
        var context = await W.Resolver(caller).ResolveAsync(anchor.Calendar.ScopeKey, viewer);
        var real = W.Validator(caller.Db);
        var validator = new Mock<ICalendarAnchorValidator>(MockBehavior.Strict);
        validator.Setup(v => v.ValidateAsync(It.IsAny<CellAnchor>())).Returns<CellAnchor>(real.ValidateAsync);
        var service = new CellLabelService(caller.Db, validator.Object, W.JobTypes(caller.Db), _names.Object, caller.Tenant, Localizer().Object);
        return (await service.GetLabelsAsync(anchor, context), validator);
    }

    [Theory]
    [InlineData(W.Ina)]       // inactive
    [InlineData(W.Rina)]      // no job type
    [InlineData(W.Mila)]      // a Mil account
    [InlineData(W.Bob)]       // another desk
    [InlineData(Nobody)]      // does not exist
    public async Task ForAPersonTheTeamPageDoesNotList_TheValidatorIsNeverAsked(int target)
    {
        var (labels, validator) = await LabelsAsync(TeamViewer, target);

        labels.Row.Should().Be(Unavailable);
        validator.Verify(v => v.ValidateAsync(It.IsAny<CellAnchor>()), Times.Never,
            "the gate answers first, so an inactive member costs no more than an unknown id");
    }

    [Theory]
    [InlineData(W.Alice, "User 20")]
    [InlineData(W.Carol, "User 22")]
    public async Task ForAListedPerson_TheValidatorIsStillAsked_AndTheNameIsGiven(int target, string name)
    {
        var (labels, validator) = await LabelsAsync(TeamViewer, target);

        labels.Row.Should().Be(name);
        validator.Verify(v => v.ValidateAsync(It.IsAny<CellAnchor>()), Times.Once);
    }

    [Theory]
    [InlineData(W.Ina, "User 26")]
    [InlineData(W.Rina, "User 35")]
    [InlineData(W.Bob, Unavailable)]
    [InlineData(Nobody, Unavailable)]
    public async Task OutsideATeamProjection_TheValidatorIsAskedAsBefore_AndTheDesksOwnViewerKeepsTheirNames(int target, string row)
    {
        var (labels, validator) = await LabelsAsync(DeskMember, target);

        labels.Row.Should().Be(row);
        validator.Verify(v => v.ValidateAsync(It.IsAny<CellAnchor>()), Times.Once);
    }

    // ---- m3: the container's gate is the one that is used ---------------------------------------------------------------------------

    [Fact]
    public async Task TheContainerBuildsTheServiceWithTheRegisteredGate()
    {
        var anchor = H.Person(H.OverviewDesk1, W.Ina);
        using var caller = _world.As(DeskMember);
        var gate = new Mock<ITeamProjectionRoster>(MockBehavior.Strict);
        gate.Setup(g => g.HidesAsync(It.IsAny<CalendarContext>(), It.IsAny<CellAnchor>())).ReturnsAsync(true);
        var services = new ServiceCollection();
        services.AddSingleton<AppDbContext>(caller.Db);
        services.AddSingleton<ICalendarAnchorValidator>(W.Validator(caller.Db));
        services.AddSingleton<IJobTypeService>(W.JobTypes(caller.Db));
        services.AddSingleton(_names.Object);
        services.AddSingleton<ITenantResolver>(caller.Tenant);
        services.AddSingleton(Localizer().Object);
        services.AddSingleton(gate.Object);
        services.AddScoped<ICellLabelService, CellLabelService>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var labels = await scope.ServiceProvider.GetRequiredService<ICellLabelService>()
            .GetLabelsAsync(anchor, CalendarContext.Viewable(anchor.Calendar, W.Project1));

        gate.Verify(g => g.HidesAsync(It.IsAny<CalendarContext>(), anchor), Times.Once,
            "the instance DI registered (mockable, one gate) is the one the service asks");
        labels.Row.Should().Be(Unavailable, "the registered gate said hidden");
    }
}
