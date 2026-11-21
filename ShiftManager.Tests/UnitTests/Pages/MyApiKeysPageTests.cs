using System.Globalization;
using System.Net;
using System.Resources;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using ShiftManager.Data;
using ShiftManager.Data.SeedData;
using ShiftManager.Models.Api;
using ShiftManager.Pages.My;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// /My/ApiKeys page model (P0-08 fix round 1): the response that shows a just-revealed key is never cacheable, and the
/// page's API-key messages agree with their resources in both languages.
///
/// Runs the real page model on the real <see cref="ApiKeyService"/> (<see cref="ApiKeyTestDb"/>) with the real
/// SharedResources localizer, configured as Program.cs configures it (<c>AddLocalization()</c>, no ResourcesPath).
///
/// It also renders the page's per-key reveal cell (<c>_ApiKeyRevealState.cshtml</c>) through the P0-10
/// <see cref="RazorPartialRenderer"/> (the page itself cannot be rendered without <c>_Layout</c>'s signed-in chrome):
/// an unrevealed key shows the Reveal form unless it has expired, an expired one shows why instead, a revealed one is masked.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class MyApiKeysPageTests : IDisposable
{
    private const string NoStore = "no-store, no-cache, must-revalidate, max-age=0";
    private const string RevealStatePartial = "~/Pages/My/_ApiKeyRevealState.cshtml";
    private const string RevealStatePage = "/My/ApiKeys";   // the page the cell sits in: its form posts to this page's Reveal handler
    private const string MaskedKey = "sk_••••••••";

    private static readonly ResourceManager Resources =
        new("ShiftManager.Resources.SharedResources", typeof(SharedResources).Assembly);

    private readonly RazorPartialRenderer _renderer;

    private ApiKeyTestDb _db = null!;

    public MyApiKeysPageTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private async Task<ApiKeyTestDb> DbAsync() => _db = await ApiKeyTestDb.CreateAsync();

    public void Dispose() => _db?.Dispose();

    private static StringLocalizer<SharedResources> RealLocalizer() =>
        new StringLocalizer<SharedResources>(
            new ResourceManagerStringLocalizerFactory(Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance));

    private static ApiKeysModel Model(AppDbContext ctx, int userId, bool isAdmin = false)
    {
        var grants = new Mock<IGrantService>();
        grants.Setup(g => g.HasGrantAsync(userId, "AccessAdminNavigation")).ReturnsAsync(isAdmin);
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabled(FeatureFlagSeed.Flags.EnableApiKeyManagement, null, null)).Returns(true);

        var model = new ApiKeysModel(ApiKeyTestDb.NewService(ctx), grants.Object, flags.Object,
            NullLogger<ApiKeysModel>.Instance, RealLocalizer());
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)),
                new Claim("CompanyId", ApiKeyTestDb.CompanyId.ToString(CultureInfo.InvariantCulture)),
            }, "test")),
        };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    [Fact]
    public async Task TheGetThatShowsAJustRevealedKey_IsSentNoStore()
    {
        var db = await DbAsync();
        var keyId = await db.CreateApprovedKeyAsync();

        string? revealed;
        await using (var ctx = db.CreateContext())
        {
            var post = Model(ctx, ApiKeyTestDb.OwnerId);
            (await post.OnPostRevealAsync(keyId)).Should().BeOfType<RedirectToPageResult>();
            revealed = post.GeneratedApiKey;
        }
        revealed.Should().StartWith("sk_", "the reveal carries the key to the next GET once");

        await using (var ctx = db.CreateContext())
        {
            var get = Model(ctx, ApiKeyTestDb.OwnerId);
            get.GeneratedApiKey = revealed; // what the TempData filter loads into the property on the redirected GET

            (await get.OnGetAsync()).Should().BeOfType<PageResult>();

            var headers = get.HttpContext.Response.Headers;
            headers.CacheControl.ToString().Should().Be(NoStore,
                "Back/Forward or the disk cache on a shared workstation must not show the key again");
            headers.Pragma.ToString().Should().Be("no-cache");
        }
    }

    [Fact]
    public async Task AGetWithoutARevealedKey_LeavesCachingAlone()
    {
        var db = await DbAsync();
        await db.CreateApprovedKeyAsync();
        await using var ctx = db.CreateContext();
        var get = Model(ctx, ApiKeyTestDb.OwnerId);

        (await get.OnGetAsync()).Should().BeOfType<PageResult>();

        get.HttpContext.Response.Headers.ContainsKey("Cache-Control").Should().BeFalse();
        get.HttpContext.Response.Headers.ContainsKey("Pragma").Should().BeFalse();
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task TheApprovalMessage_IsItsResourceText_WhichTakesNoArgument(string cultureName)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var expected = Resources.GetString("ApiKey_Success_Approved", culture);
        expected.Should().NotBeNullOrEmpty();
        expected.Should().NotContain("{", "the call passes no argument, so the text must have no placeholder");

        var db = await DbAsync();
        var (request, _) = await db.WithServiceAsync(s =>
            s.RequestApiKeyAsync(ApiKeyTestDb.CompanyId, ApiKeyTestDb.OwnerId, "k", "integration", ApiKeyTestDb.Scopes));

        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = culture;
        try
        {
            await using var ctx = db.CreateContext();
            var approve = Model(ctx, ApiKeyTestDb.ApproverId, isAdmin: true);

            (await approve.OnPostApproveAsync(request!.Id, reviewNotes: null, approvedScopes: null)).Should().BeOfType<RedirectToPageResult>();

            approve.TempData["SuccessMessage"].Should().Be(expected);
            approve.GeneratedApiKey.Should().BeNull("the approver never receives a key");
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    // ---- the reveal cell: Reveal form / "expired" statement / masked key ------------------------------------------

    private static ApiKey KeyRow(int id, bool revealed, TimeSpan? expiresIn) => new()
    {
        Id = id,
        Name = "key-" + id.ToString(CultureInfo.InvariantCulture),
        Scopes = ApiKeyTestDb.Scopes,
        CompanyId = ApiKeyTestDb.CompanyId,
        CreatedBy = ApiKeyTestDb.OwnerId,
        IsActive = true,
        RevealedAt = revealed ? DateTime.UtcNow.AddHours(-2) : null,
        ExpiresAt = expiresIn.HasValue ? DateTime.UtcNow + expiresIn.Value : null,
    };

    private static TimeSpan? Days(int? days) => days.HasValue ? TimeSpan.FromDays(days.Value) : null;

    /// <summary>The cell as the browser gets it, entity-decoded so Hebrew text and the mask can be compared as written.</summary>
    private async Task<string> RenderRevealStateAsync(ApiKey key, string cultureName = "en-US") =>
        WebUtility.HtmlDecode(await _renderer.RenderAsync(RevealStatePartial, key, CultureInfo.GetCultureInfo(cultureName), RevealStatePage));

    private static string RevealFormMarker(int keyId) => $"data-reveal-key-id=\"{keyId}\"";

    private static string Text(string resourceKey, string cultureName) =>
        Resources.GetString(resourceKey, CultureInfo.GetCultureInfo(cultureName))!;

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task AnExpiredUnrevealedKey_ShowsNoRevealForm_AndSaysItHasExpired(string cultureName)
    {
        var key = KeyRow(101, revealed: false, expiresIn: TimeSpan.FromDays(-1));

        var html = await RenderRevealStateAsync(key, cultureName);

        html.Should().NotContain(RevealFormMarker(101), "the reveal would only be refused: the key has expired");
        html.Should().NotContain("<form").And.NotContain("<button");
        html.Should().NotContain(Text("ApiKey_RevealButton", cultureName)).And.NotContain(Text("ApiKey_RevealHint", cultureName));
        html.Should().Contain(Text("ApiKey_Error_RevealExpired", cultureName), "the page says why there is no Reveal button");
        html.Should().NotContain(MaskedKey, "an unrevealed key is not masked, it was never shown");
    }

    [Theory]
    [InlineData(1)]     // expires tomorrow
    [InlineData(null)]  // never expires
    public async Task AnUnexpiredUnrevealedKey_ShowsTheRevealForm_AsBefore(int? expiresInDays)
    {
        var key = KeyRow(102, revealed: false, expiresIn: Days(expiresInDays));

        var html = await RenderRevealStateAsync(key);

        html.Should().Contain(RevealFormMarker(102));
        html.Should().Contain("<form method=\"post\"").And.Contain("action=\"/My/ApiKeys?handler=Reveal\"").And.Contain("name=\"keyId\" value=\"102\"");
        html.Should().Contain(Text("ApiKey_RevealButton", "en-US")).And.Contain(Text("ApiKey_RevealHint", "en-US"));
        html.Should().NotContain(Text("ApiKey_Error_RevealExpired", "en-US"));
        html.Should().NotContain(MaskedKey);
    }

    [Theory]
    [InlineData(1)]     // expires tomorrow
    [InlineData(null)]  // never expires
    [InlineData(-1)]    // expired since, but its owner revealed it: still the masked key, as before
    public async Task ARevealedKey_ShowsTheMaskedKey_AndNoForm(int? expiresInDays)
    {
        var key = KeyRow(103, revealed: true, expiresIn: Days(expiresInDays));

        var html = await RenderRevealStateAsync(key);

        html.Should().Contain(MaskedKey);
        html.Should().NotContain(RevealFormMarker(103)).And.NotContain("<form").And.NotContain("<button");
        html.Should().NotContain(Text("ApiKey_Error_RevealExpired", "en-US"));
    }

    [Fact]
    public async Task TheKeysThePageLoads_ShowTheirRevealStateFromTheStoredExpiry()
    {
        // The page lists every ACTIVE key of the owner, expired ones included (ListUserKeysAsync), so the expired
        // decision is made per key at render time. Real keys, real SQLite round trip of ExpiresAt, then the cell.
        var db = await DbAsync();
        var expired = await db.CreateApprovedKeyAsync(expiresAt: DateTime.UtcNow.AddDays(-1));
        var current = await db.CreateApprovedKeyAsync(expiresAt: DateTime.UtcNow.AddDays(30));
        var revealed = await db.CreateApprovedKeyAsync();
        (await db.RevealAsync(revealed, ApiKeyTestDb.OwnerId)).error.Should().BeNull();

        await using var ctx = db.CreateContext();
        var get = Model(ctx, ApiKeyTestDb.OwnerId);
        (await get.OnGetAsync()).Should().BeOfType<PageResult>();
        get.ActiveKeys.Select(k => k.Id).Should().BeEquivalentTo(new[] { expired, current, revealed });

        var expiredHtml = await RenderRevealStateAsync(get.ActiveKeys.Single(k => k.Id == expired));
        var currentHtml = await RenderRevealStateAsync(get.ActiveKeys.Single(k => k.Id == current));
        var revealedHtml = await RenderRevealStateAsync(get.ActiveKeys.Single(k => k.Id == revealed));

        expiredHtml.Should().NotContain(RevealFormMarker(expired)).And.Contain(Text("ApiKey_Error_RevealExpired", "en-US"));
        currentHtml.Should().Contain(RevealFormMarker(current));
        revealedHtml.Should().Contain(MaskedKey).And.NotContain(RevealFormMarker(revealed));
    }

    [Fact]
    public void EveryRevealRefusal_IsTranslatedInBothLanguages()
    {
        var keys = new[]
        {
            ApiKeyRevealErrors.NotFound, ApiKeyRevealErrors.NotOwner, ApiKeyRevealErrors.Inactive,
            ApiKeyRevealErrors.Expired, ApiKeyRevealErrors.AlreadyRevealed,
        };
        var english = CultureInfo.GetCultureInfo("en-US");
        var hebrew = CultureInfo.GetCultureInfo("he-IL");

        foreach (var key in keys)
        {
            var en = Resources.GetString(key, english);
            var he = Resources.GetString(key, hebrew);
            en.Should().NotBeNullOrEmpty($"{key} needs an English text");
            he.Should().NotBeNullOrEmpty($"{key} needs a Hebrew text");
            he.Should().NotBe(en, $"{key} must be translated, not fall back to English");
        }
    }
}
