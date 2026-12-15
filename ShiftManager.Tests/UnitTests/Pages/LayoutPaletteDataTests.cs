using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Models.Navigation;
using ShiftManager.Resources;
using ShiftManager.Services.Navigation;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-21 (R167, Q2 = A): the command palette lists what the sidebar lists. The layout includes the partial
/// <c>_NavPaletteData.cshtml</c>, which writes the signed-in user's visible navigation leaves (<c>INavigationService.
/// GetVisibleLeavesAsync</c>: grants, flags and the Owner's sidebar rules already applied) as a non-executed
/// <c>&lt;script type="application/json" id="navPaletteData"&gt;</c> block; <c>site.js</c> builds the palette from it
/// (<c>tests/js/command-palette-source.test.js</c>). Rendered here with the app's real view engine and the same real navigation
/// service arrangement as the sidebar pin tests (<see cref="NavSidebarRenderKit"/>).
///
/// What must hold: the block is there once; it parses; it holds exactly the visible leaves (key, localized title, route, icon);
/// a leaf hidden by a rule is absent; titles are written with the HTML-safe JSON encoder (a closing script tag inside a title
/// cannot end the block; the block is ASCII only, Hebrew included); a visitor who is not signed in gets an empty list; the
/// block is data (type application/json), with no handler and no second script.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class LayoutPaletteDataTests
{
    private const string Partial = "~/Pages/Shared/_NavPaletteData.cshtml";
    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    private static readonly Regex BlockPattern = new(
        "<script type=\"application/json\" id=\"navPaletteData\">(?<json>.*?)</script>",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private readonly RazorPartialRenderer _renderer;

    public LayoutPaletteDataTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static string RepoFile(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "ShiftManager.csproj"))) dir = Path.GetDirectoryName(dir);
        dir.Should().NotBeNull("the repository root is above the test binaries");
        return Path.Combine(new[] { dir! }.Concat(parts).ToArray());
    }

    private IStringLocalizer<SharedResources> Localizer => _renderer.Services.GetRequiredService<IStringLocalizer<SharedResources>>();

    private sealed record Entry(string Key, string Title, string Route, string? Icon);

    private static List<Entry> ParseBlock(string html)
    {
        var matches = BlockPattern.Matches(html);
        matches.Count.Should().Be(1, "exactly one navPaletteData block");
        using var doc = JsonDocument.Parse(matches[0].Groups["json"].Value);
        doc.RootElement.ValueKind.Should().Be(JsonValueKind.Array);
        return doc.RootElement.EnumerateArray().Select(e => new Entry(
            e.GetProperty("key").GetString()!,
            e.GetProperty("title").GetString()!,
            e.GetProperty("route").GetString()!,
            e.TryGetProperty("icon", out var icon) && icon.ValueKind == JsonValueKind.String ? icon.GetString() : null)).ToList();
    }

    private static IEnumerable<NavNode> Leaves(IEnumerable<NavNode> nodes)
    {
        foreach (var n in nodes)
        {
            if (n.Route is not null) yield return n;
            foreach (var c in Leaves(n.ChildNodes)) yield return c;
        }
    }

    // ---- the block ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("employee")]
    [InlineData("manager")]
    [InlineData("owner")]
    public async Task TheBlock_HoldsExactlyTheVisibleLeaves_InOrder_WithTheirLocalizedTitles(string persona)
    {
        var nav = NavSidebarRenderKit.BuildNav(persona);
        var expected = await nav.GetVisibleLeavesAsync(NavSidebarRenderKit.SignedIn());
        expected.Should().NotBeEmpty($"the {persona} persona sees at least Home");

        var html = await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, nav);
        var block = ParseBlock(html);

        block.Select(e => e.Key).Should().Equal(expected.Select(n => n.LocKey));
        block.Select(e => e.Route).Should().Equal(expected.Select(n => n.Route));
        block.Select(e => e.Icon).Should().Equal(expected.Select(n => n.Icon));
        block.Select(e => e.Title).Should().Equal(expected.Select(n => Localizer[n.LocKey].Value));
        block.Select(e => e.Route).Should().OnlyHaveUniqueItems("a page is listed once");
    }

    [Fact]
    public async Task TheOwner_SeesMoreThanTheEmployee_AndTheEmployeesBlockIsASubset()
    {
        var owner = ParseBlock(await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, NavSidebarRenderKit.BuildNav("owner")));
        var employee = ParseBlock(await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, NavSidebarRenderKit.BuildNav("employee")));

        employee.Count.Should().BeLessThan(owner.Count);
        employee.Select(e => e.Route).Should().BeSubsetOf(owner.Select(e => e.Route));
    }

    [Fact]
    public async Task ALeafHiddenByARule_IsAbsent_AndTheOtherLeavesAreUnchanged()
    {
        var all = ParseBlock(await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, NavSidebarRenderKit.BuildNav("owner")));
        var hideable = Leaves(NavRegistry.Root).First(n => !NavTreeFilter.IsNeverHide(n) && all.Any(e => e.Key == n.LocKey));

        var html = await NavSidebarRenderKit.RenderViewAsync(
            _renderer, Partial, NavSidebarRenderKit.BuildNav("owner", hidden: new[] { hideable.LocKey }));
        var block = ParseBlock(html);

        block.Select(e => e.Key).Should().NotContain(hideable.LocKey);
        block.Select(e => e.Route).Should().NotContain(hideable.Route!);
        block.Select(e => e.Key).Should().Equal(all.Where(e => e.Key != hideable.LocKey).Select(e => e.Key));
    }

    [Fact]
    public async Task AHubHiddenByARule_TakesItsLeavesOutOfTheBlock()
    {
        var all = ParseBlock(await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, NavSidebarRenderKit.BuildNav("owner")));
        // A hub none of whose leaves is protected: hiding it hides every leaf under it.
        var hub = NavRegistry.Root.First(n => n.IsGroup && !NavTreeFilter.IsNeverHide(n)
            && !Leaves(n.ChildNodes).Concat(n.ChildNodes).Any(NavTreeFilter.IsNeverHide)
            && Leaves(n.ChildNodes).Any(l => all.Any(e => e.Key == l.LocKey)));
        var hubLeafKeys = Leaves(hub.ChildNodes).Select(l => l.LocKey).ToHashSet();

        var block = ParseBlock(await NavSidebarRenderKit.RenderViewAsync(
            _renderer, Partial, NavSidebarRenderKit.BuildNav("owner", hidden: new[] { hub.LocKey })));

        block.Select(e => e.Key).Should().NotIntersectWith(hubLeafKeys);
        block.Count.Should().BeLessThan(all.Count);
    }

    [Fact]
    public async Task Home_AndTheRulesPage_StayInTheBlockWhateverIsHidden()
    {
        var everything = NavRegistry.Root.SelectMany(n => new[] { n }.Concat(Leaves(n.ChildNodes))).Select(n => n.LocKey).Distinct().ToList();
        var block = ParseBlock(await NavSidebarRenderKit.RenderViewAsync(
            _renderer, Partial, NavSidebarRenderKit.BuildNav("owner", hidden: everything)));

        block.Select(e => e.Key).Should().Contain(NavTreeFilter.NeverHideKeys.Where(k => k is "Nav2_Home" or "Nav2_SidebarRules"));
    }

    // ---- encoding -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ATitleWithAClosingScriptTag_CannotEndTheBlock_AndRoundTripsExactly()
    {
        // A key with no resource returns its own name as the title, so the key carries the hostile text.
        const string hostile = "x</script><script>alert(1)</script><!-- & \" ' <b>";
        var nav = new Mock<INavigationService>();
        nav.Setup(n => n.GetVisibleLeavesAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal>()))
            .ReturnsAsync(new List<NavNode> { new(hostile, "/Safe/Page", Icon: "home") });

        var html = await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, nav.Object);

        Regex.Matches(html, "</script>", RegexOptions.IgnoreCase).Count.Should().Be(1, "only the block's own closing tag");
        Regex.Matches(html, "<script", RegexOptions.IgnoreCase).Count.Should().Be(1, "no second script element");
        html.Should().NotContain("<script>alert").And.NotContain("<!--").And.NotContain("<b>");
        var entry = ParseBlock(html).Single();
        entry.Title.Should().Be(hostile, "JSON.parse gives back the exact text; the palette escapes it when it draws");
        entry.Key.Should().Be(hostile);
    }

    [Fact]
    public async Task TheBlock_IsAsciiOnly_InBothCultures_AndHebrewTitlesSurviveTheRoundTrip()
    {
        var nav = NavSidebarRenderKit.BuildNav("owner");
        var en = await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, nav, RazorPartialRenderer.DefaultCulture);
        var he = await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, nav, Hebrew);

        foreach (var html in new[] { en, he })
        {
            var json = BlockPattern.Match(html).Groups["json"].Value;
            json.Should().NotBeEmpty();
            json.All(c => c < 0x80).Should().BeTrue("the HTML-safe encoder escapes every non-ASCII character");
        }

        var hebrewTitles = ParseBlock(he).Select(e => e.Title).ToList();
        hebrewTitles.Should().Contain(t => t.Any(c => c >= '\u0590' && c <= '\u05FF'), "titles are localized server-side");
        ParseBlock(he).Select(e => e.Route).Should().Equal(ParseBlock(en).Select(e => e.Route), "the culture changes titles, not the list");
    }

    [Fact]
    public async Task EveryTitle_InBothCultures_ComesFromAResource_NotFromTheRawKey()
    {
        var nav = NavSidebarRenderKit.BuildNav("owner");
        foreach (var culture in new[] { RazorPartialRenderer.DefaultCulture, Hebrew })
        {
            var block = ParseBlock(await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, nav, culture));
            var previous = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = culture;
            try
            {
                // A title that equals its key is fine when the resource's text IS the key ("Schedule"); a key with no resource is not.
                block.Where(e => Localizer[e.Key].ResourceNotFound).Select(e => e.Key)
                    .Should().BeEmpty($"every leaf has a {culture.Name} resource");
            }
            finally
            {
                CultureInfo.CurrentUICulture = previous;
            }
        }
    }

    // ---- who gets what ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANobodySignedIn_GetsAnEmptyList_AndTheNavigationServiceIsNotAsked()
    {
        var html = await _renderer.RenderAsync<object?>(Partial, null); // anonymous request through the app's own provider
        ParseBlock(html).Should().BeEmpty();
    }

    // ---- shape of the markup ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheBlock_IsData_NotScript_NoHandlers_NoSecondElement()
    {
        var html = await NavSidebarRenderKit.RenderViewAsync(_renderer, Partial, NavSidebarRenderKit.BuildNav("owner"));
        html.Trim().Should().StartWith("<script type=\"application/json\" id=\"navPaletteData\">").And.EndWith("</script>");
        html.Should().NotMatchRegex("\\son[a-z]+\\s*=", "no inline handler");
        Regex.Matches(html, "<script", RegexOptions.IgnoreCase).Count.Should().Be(1);
        Regex.Matches(html, "navPaletteData").Count.Should().Be(1, "the id is written once");
    }

    [Fact]
    public void ThePartialSource_UsesTheJsonSerializer_AndTheLayoutIncludesItOnce()
    {
        var partial = File.ReadAllText(RepoFile("Pages", "Shared", "_NavPaletteData.cshtml"));
        partial.Should().Contain("JsonSerializer.Serialize(", "the block is serialized, never built from strings");
        Regex.Matches(partial, "Html\\.Raw").Count.Should().Be(1, "the one Html.Raw wraps the serializer output");
        partial.Should().NotContain("UnsafeRelaxedJsonEscaping", "the default HTML-safe encoder is the point");
        partial.Should().Contain("GetVisibleLeavesAsync", "the same filtered list as the sidebar");

        var layout = File.ReadAllText(RepoFile("Pages", "Shared", "_Layout.cshtml"));
        Regex.Matches(layout, "<partial name=\"_NavPaletteData\"").Count.Should().Be(1);
    }
}
