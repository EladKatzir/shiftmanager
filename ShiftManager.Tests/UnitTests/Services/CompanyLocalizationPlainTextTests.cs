using System.Globalization;
using System.IO;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Pages.Api;
using ShiftManager.Services;
using ShiftManager.TagHelpers;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Q-OWNER-2: a desk's own label override containing <c>&amp;</c> or <c>&lt;</c> showed double-encoded ("Fish &amp;amp; Chips").
/// The service stores every override HTML-encoded (it always has: every row in the table was written that way) and returned the
/// STORED text, so each sink (Razor <c>@</c>, the <c>&lt;loc&gt;</c> tag helper's <c>SetContent</c>, attributes, e-mail bodies)
/// encoded it a second time, and the plain-text sinks (PDF / Excel / CSV exports, e-mail subjects, the Edit name dialog) showed
/// the entity text itself. The fix: the storage format is unchanged (encoded exactly once, so no migration and no mixed rows),
/// and every read decodes exactly once - callers get the plain text and their own encoding applies once. Because every row is
/// encoded exactly once, the decode is exact: a user who types a literal "&amp;amp;" gets it back unchanged.
/// Real SQLite, real resx strings.
/// </summary>
public sealed class CompanyLocalizationPlainTextTests : IDisposable
{
    private const int Desk = 1;
    private const int UserId = 10;
    private const string Key = "ShiftType_PTENC_Name";
    private const string Plain = "Fish & Chips";
    private const string Payload = "<img src=x onerror=alert(1)>&";

    private readonly CultureInfo _previousUi = CultureInfo.CurrentUICulture;
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly Mock<IAuditLogService> _audit = new();
    private readonly CompanyLocalizationService _service;

    public CompanyLocalizationPlainTextTests()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _service = new CompanyLocalizationService(_db, _cache, NullLogger<CompanyLocalizationService>.Instance, _audit.Object,
            new ResxStringLocalizer());
    }

    public void Dispose()
    {
        _cache.Dispose();
        _db.Dispose();
        _connection.Dispose();
        CultureInfo.CurrentUICulture = _previousUi;
    }

    /// <summary>The row exactly as the table holds it (bypasses the change tracker and the service).</summary>
    private Task<string> StoredAsync(string key = Key, string culture = "en-US")
        => _db.CompanyLocalizationOverrides.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.CompanyId == Desk && o.Culture == culture && o.ResourceKey == key)
            .Select(o => o.OverrideValue).SingleAsync();

    private void AddLegacyRow(string key, string storedValue)
    {
        // A row written before the fix: the service stored WebUtility.HtmlEncode(value).
        _db.CompanyLocalizationOverrides.Add(new CompanyLocalizationOverride
        {
            CompanyId = Desk, Culture = "en-US", ResourceKey = key, OverrideValue = storedValue, IsActive = true,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow, CreatedBy = UserId, UpdatedBy = UserId
        });
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
    }

    // ---- service round trip ------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnOverrideWithAnAmpersand_IsReadBackAsThePlainText()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, Plain, UserId);

        (await _service.GetOverrideValueAsync(Desk, "en-US", Key)).Should().Be(Plain);
        (await _service.GetOverridesAsync(Desk, "en-US")).Should().ContainKey(Key).WhoseValue.Should().Be(Plain);
    }

    [Fact]
    public async Task ABulkUpsert_IsReadBackAsThePlainText()
    {
        await _service.UpsertOverridesBulkAsync(Desk, "en-US", new Dictionary<string, string> { [Key] = Payload }, UserId);

        (await _service.GetOverrideValueAsync(Desk, "en-US", Key)).Should().Be(Payload);
    }

    [Fact]
    public async Task TheStorageFormat_IsUnchanged_EncodedExactlyOnce()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, Payload, UserId);

        (await StoredAsync()).Should().Be("&lt;img src=x onerror=alert(1)&gt;&amp;");
    }

    [Fact]
    public async Task ARowStoredBeforeTheFix_IsDecodedExactlyOnce()
    {
        AddLegacyRow(Key, "Fish &amp; Chips");

        (await _service.GetOverrideValueAsync(Desk, "en-US", Key)).Should().Be(Plain);
    }

    [Fact]
    public async Task ALiteralEntityTypedByTheUser_SurvivesTheRoundTrip()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, "AT&amp;T", UserId);

        (await _service.GetOverrideValueAsync(Desk, "en-US", Key)).Should().Be("AT&amp;T", "every row is encoded exactly once, so one decode is exact");
    }

    [Fact]
    public async Task TheShiftTypeNameResolver_ReturnsThePlainOverride()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, Plain, UserId);
        var type = new ShiftType { Id = 1, Key = "PTENC", NameKey = Key, NameEn = "Fallback", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0) };

        (await _service.ResolveShiftTypeNameAsync(type, Desk, "en-US")).Should().Be(Plain);
    }

    [Fact]
    public async Task SearchAndGetOverride_ReturnThePlainText_AndNeverWriteItBack()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, Plain, UserId);

        var found = await _service.SearchOverridesAsync(Desk, "en-US");
        found.Single(o => o.ResourceKey == Key).OverrideValue.Should().Be(Plain);
        (await _service.GetOverrideAsync(Desk, "en-US", Key))!.OverrideValue.Should().Be(Plain);

        // a later save in the same request (another upsert, a delete) must not persist the decoded text
        await _service.UpsertOverrideAsync(Desk, "en-US", "Other_PTENC", "x", UserId);
        await _service.DeleteOverrideAsync(Desk, "en-US", "Other_PTENC", UserId);
        (await StoredAsync()).Should().Be("Fish &amp; Chips");
    }

    [Fact]
    public async Task Search_FindsAnOverrideByTheTextAsTyped()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, Payload, UserId);

        (await _service.SearchOverridesAsync(Desk, "en-US", "<img")).Should().ContainSingle(o => o.ResourceKey == Key);
    }

    [Fact]
    public async Task TheAuditOfAnUpdate_RecordsTheOldValueAsPlainText()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, Plain, UserId);
        string? details = null;
        _audit.Setup(a => a.LogUserActionAsync(UserId, "LocalizationOverrideUpdated", It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string>()))
            .Callback<int, string, string, int?, string, string>((_, _, _, _, _, d) => details = d)
            .Returns(Task.CompletedTask);

        await _service.UpsertOverrideAsync(Desk, "en-US", Key, "Fish & Rice", UserId);

        details.Should().NotBeNull();
        JsonDocument.Parse(details!).RootElement.GetProperty("oldValue").GetString().Should().Be(Plain);
    }

    // ---- sinks: the <loc> tag helper and the client localization API ------------------------------------------------

    private static ITenantResolver Tenant(int desk)
    {
        var tenant = new Mock<ITenantResolver>();
        tenant.Setup(t => t.GetCurrentTenantId()).Returns(desk);
        return tenant.Object;
    }

    private async Task<string> RenderLocAsync(string key)
    {
        var helper = new LocalizationTagHelper(new ResxStringLocalizer(), _service,
            new HttpContextAccessor { HttpContext = new DefaultHttpContext() }, Tenant(Desk)) { Key = key };
        var context = new TagHelperContext(new TagHelperAttributeList(), new Dictionary<object, object>(), "ptenc");
        var output = new TagHelperOutput("loc", new TagHelperAttributeList(),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        await helper.ProcessAsync(context, output);
        await using var writer = new StringWriter(CultureInfo.InvariantCulture);
        output.WriteTo(writer, HtmlEncoder.Default);
        return writer.ToString();
    }

    [Fact]
    public async Task TheLocTagHelper_EncodesTheOverrideOnce()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, Plain, UserId);

        var html = await RenderLocAsync(Key);

        html.Should().Contain(">Fish &amp; Chips</span>").And.NotContain("&amp;amp;");
    }

    [Fact]
    public async Task TheLocTagHelper_RendersMarkupInAnOverrideAsText()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, Payload, UserId);

        var html = await RenderLocAsync(Key);

        html.Should().NotContain("<img");
        html.Should().Contain(">&lt;img src=x onerror=alert(1)&gt;&amp;</span>");
    }

    [Fact]
    public async Task TheLocalizationApi_ShipsThePlainText_AndItsJsonEscapesMarkup()
    {
        await _service.UpsertOverrideAsync(Desk, "en-US", Key, Payload, UserId);
        var page = new LocalizationModel(new ResxStringLocalizer(), _service, NullLogger<LocalizationModel>.Instance)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("CompanyId", Desk.ToString(CultureInfo.InvariantCulture)) }, "ptenc"))
                }
            }
        };

        var result = (JsonResult)await page.OnGetAsync(Key);

        var values = (Dictionary<string, string>)result.Value!;
        values[Key].Should().Be(Payload, "the client applies it with setAttribute / textContent, which encode for themselves");
        JsonSerializer.Serialize(values).Should().NotContain("<img", "the default JSON encoder escapes markup characters");
    }
}
