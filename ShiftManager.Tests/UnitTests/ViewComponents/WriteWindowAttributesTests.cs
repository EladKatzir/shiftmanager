using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// UI-02 fix round 2, review N3. The shared floating pencil (R116) is the one write affordance that is not date-windowed:
/// the row flag <c>data-anchor-writable</c> is computed once, at today, while the write endpoints refuse a date outside
/// 2000-01-01 .. today + 2 years (<see cref="CalendarAnchorValidator.MinDate"/>, <see cref="CalendarAnchorValidator.MaxYearsAhead"/>,
/// today from the injected <see cref="TimeProvider"/>). So the grid root now carries the writable window as
/// <c>data-annotation-write-from</c> / <c>data-annotation-write-to</c> (inclusive, <c>yyyy-MM-dd</c>) for the script that
/// shows the pencil to clamp to. Emitted exactly where the shared pencil is (switch on AND a writable row), taken from the
/// validator's own constants, and checked here against the real validator's verdicts, never against copied numbers.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class WriteWindowAttributesTests : IAsyncLifetime
{
    private static readonly DateOnly D = W.D;
    private static readonly DateOnly Start = new(2099, 1, 3);

    private readonly RazorPartialRenderer _host;
    private H _h = null!;

    public WriteWindowAttributesTests(RazorPartialRenderer host)
    {
        _host = host;
        CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;
    }

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private async Task<CalendarAnnotationGrid> BuildAsync(int userId, DateOnly first, params string[] rowIds)
    {
        using var caller = _h.World.As(userId);
        var config = AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null)!;
        config.Enabled = true;
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(D)), new W.FixedTime(D));
        var grid = await builder.BuildAsync(config, userId, first, first.AddDays(6), rowIds);
        grid.Should().NotBeNull();
        return grid!;
    }

    /// <summary>The real grid model of the page-level pins (shift-100 / user-21 ...), with a builder-built annotation load.</summary>
    private Task<string> RenderAsync(AnnotationConfig? config, CalendarAnnotationGrid grid)
    {
        var model = CalendarGridSwitchOffPinTests.Grid("shifts");
        model.AnnotationConfig = config;
        model.Annotations = grid;
        return _host.RenderAsync(CalendarGridSwitchOffPinTests.GridView, model);
    }

    private static AnnotationConfig Enabled()
    {
        var config = AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null)!;
        config.Enabled = true;
        return config;
    }

    private static string RootTag(string html)
    {
        var match = Regex.Match(html, "<div class=\"excel-calendar [^>]*>", RegexOptions.Singleline);
        match.Success.Should().BeTrue("the grid root renders");
        return match.Value;
    }

    private static DateOnly Attribute(string root, string name)
    {
        var match = Regex.Match(root, "\\s" + Regex.Escape(name) + "=\"(?<v>[^\"]*)\"");
        match.Success.Should().BeTrue("{0} is on the grid root", name);
        return DateOnly.ParseExact(match.Groups["v"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private async Task<bool> ValidatesAsync(DateOnly day)
    {
        // a header is valid on every calendar and needs no roster, so the verdict is the date window's alone
        var verdict = await W.Validator(_h.World.Db, new W.FixedTime(D)).ValidateAsync(H.Header(H.ShiftsM1, day));
        return verdict.Ok;
    }

    private const string From = "data-annotation-write-from";
    private const string To = "data-annotation-write-to";

    // ---- present, and the validator's bounds -----------------------------------------------------------------------------

    [Fact]
    public async Task AWriterWithTheSwitchOn_GetsTheWindowOnTheGridRoot_EqualToTheValidatorsBounds()
    {
        var grid = await BuildAsync(W.PMoleculeAdmin, Start, "shift-100", "user-21");

        var root = RootTag(await RenderAsync(Enabled(), grid));

        Attribute(root, From).Should().Be(CalendarAnchorValidator.MinDate);
        Attribute(root, To).Should().Be(D.AddYears(CalendarAnchorValidator.MaxYearsAhead), "today from the same TimeProvider the validator uses");
    }

    [Fact]
    public async Task TheBoundsAreExactlyWhereTheRealValidatorFlips_InclusiveAtBothEnds()
    {
        var grid = await BuildAsync(W.PMoleculeAdmin, Start, "shift-100", "user-21");
        var root = RootTag(await RenderAsync(Enabled(), grid));
        var from = Attribute(root, From);
        var to = Attribute(root, To);

        (await ValidatesAsync(from)).Should().BeTrue("the first writable day");
        (await ValidatesAsync(from.AddDays(-1))).Should().BeFalse("one day before the window the endpoint answers 400");
        (await ValidatesAsync(to)).Should().BeTrue("the last writable day");
        (await ValidatesAsync(to.AddDays(1))).Should().BeFalse("one day after the window the endpoint answers 400");
    }

    [Fact]
    public async Task TheWindowSitsOnTheRootTag_AfterTheEnabledMarker_AndNowhereElse()
    {
        var grid = await BuildAsync(W.PMoleculeAdmin, Start, "shift-100");

        var html = await RenderAsync(Enabled(), grid);

        RootTag(html).Should().MatchRegex("data-annotations-enabled data-annotation-write-from=\"\\d{4}-\\d{2}-\\d{2}\" data-annotation-write-to=\"\\d{4}-\\d{2}-\\d{2}\">$");
        Regex.Matches(html, From).Count.Should().Be(1, "once, on the root: not on rows or cells");
    }

    [Fact]
    public async Task TheWindowIsOnTheRootExactlyWhenTheSharedPencilIs()
    {
        var writer = await BuildAsync(W.PMoleculeAdmin, Start, "shift-100");
        var htmlWriter = await RenderAsync(Enabled(), writer);
        htmlWriter.Should().Contain("cal-annot__edit--floating");
        RootTag(htmlWriter).Should().Contain(From).And.Contain(To);

        // an employee writes only their own day: on a shift row (a slot) nothing is writable, so no shared pencil, no window
        var reader = await BuildAsync(W.PEmployee, Start, "shift-100");
        var htmlReader = await RenderAsync(Enabled(), reader);
        htmlReader.Should().NotContain("cal-annot__edit--floating");
        RootTag(htmlReader).Should().NotContain(From).And.NotContain(To);
    }

    // ---- absent -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithTheSwitchOff_NoWindowIsWritten_AndTheBytesArePinned(bool disabledConfig)
    {
        var grid = await BuildAsync(W.PMoleculeAdmin, Start, "shift-100", "user-21");
        var config = disabledConfig
            ? new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = false }
            : null;

        var html = await RenderAsync(config, grid);

        html.Should().NotContain(From).And.NotContain(To);
        CalendarGridSwitchOffPinTests.AssertPinned(html, CalendarGridSwitchOffPinTests.PinGridShifts);
    }

    [Fact]
    public async Task WithTheSwitchOnButNothingLoaded_NoWindowIsWritten()
    {
        var model = CalendarGridSwitchOffPinTests.Grid("shifts");
        model.AnnotationConfig = Enabled();
        model.Annotations = null;

        var html = await _host.RenderAsync(CalendarGridSwitchOffPinTests.GridView, model);

        html.Should().NotContain(From).And.NotContain(To);
    }
}
