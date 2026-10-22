using System.Globalization;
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
/// </summary>
public sealed class MyApiKeysPageTests : IDisposable
{
    private const string NoStore = "no-store, no-cache, must-revalidate, max-age=0";

    private static readonly ResourceManager Resources =
        new("ShiftManager.Resources.SharedResources", typeof(SharedResources).Assembly);

    private ApiKeyTestDb _db = null!;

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
