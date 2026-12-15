using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Q-OWNER-2, the Razor half: a desk's own name override for a shift type (written through the REAL
/// <see cref="CompanyLocalizationService"/>, which stores it HTML-encoded) is shown on the Blueprints row encoded exactly once -
/// "Fish &amp;amp; Chips" was on screen before - and markup in it stays text (title, <c>data-shift-name</c>, the Edit name dialog's
/// <c>data-name-en</c>). The row is rendered through the real partial; the page model resolves names with the real service.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class BlueprintsOverrideNameEncodingTests : IDisposable
{
    private const string RowView = "~/Pages/Owner/_ShiftTypeRow.cshtml";
    private const string PagePath = "/Owner/Blueprints";
    private const string NameKey = "ShiftType_MORNING_Name"; // the kit's MORNING of Alhut carries this name key

    private readonly K _kit = K.Create();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly RazorPartialRenderer _renderer;

    public BlueprintsOverrideNameEncodingTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public void Dispose()
    {
        _cache.Dispose();
        _kit.Dispose();
    }

    private CompanyLocalizationService RealNames(ShiftManager.Data.AppDbContext db)
        => new(db, _cache, NullLogger<CompanyLocalizationService>.Instance, Mock.Of<IAuditLogService>(), K.RealLocalizer());

    private async Task<string> RenderWithOverrideAsync(string englishName)
    {
        await RealNames(_kit.Db).UpsertOverrideAsync(K.DeskA, "en-US", NameKey, englishName, K.EditorAll);
        _kit.Db.ChangeTracker.Clear();

        var model = _kit.Model(K.EditorAll, configure: p => p.Names = RealNames(p.Db));
        await model.OnGetAsync();
        return await _renderer.RenderAsync(RowView, model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == K.StMorningAlhut)),
            CultureInfo.GetCultureInfo("en-US"), PagePath);
    }

    private static string Attribute(string html, string name)
    {
        var m = Regex.Match(html, name + "=\"([^\"]*)\"");
        m.Success.Should().BeTrue("the row must carry {0}", name);
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    [Fact]
    public async Task AnOverrideWithAnAmpersand_IsShownEncodedOnce()
    {
        var html = await RenderWithOverrideAsync("Fish & Chips");

        html.Should().Contain("<strong>Fish &amp; Chips</strong>").And.NotContain("&amp;amp;");
        Attribute(html, "data-shift-name").Should().Be("Fish & Chips");
        Attribute(html, "data-name-en").Should().Be("Fish & Chips", "the Edit name dialog opens with the name as typed");
    }

    [Fact]
    public async Task MarkupInAnOverride_IsRenderedAsText()
    {
        const string payload = "<img src=x onerror=alert(1)>&";

        var html = await RenderWithOverrideAsync(payload);

        html.Should().NotContain("<img");
        html.Should().Contain("<strong>&lt;img src=x onerror=alert(1)&gt;&amp;</strong>");
        Attribute(html, "data-shift-name").Should().Be(payload);
    }
}
