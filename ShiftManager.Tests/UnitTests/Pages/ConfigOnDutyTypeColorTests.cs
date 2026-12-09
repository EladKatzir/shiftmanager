using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Data;
using ShiftManager.Pages.Admin;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-01b: <c>Admin/Config</c> "Add on-duty type" (the page's only writer of <c>OnDutyTypeConfig.Color</c>; it has no
/// edit handler) stored <c>Color.Trim()</c> unvalidated, and the stored value is later pasted into inline styles (the
/// On-Call legend and calendar row, this page's own type list). It now behaves like the already-sanitizing sibling
/// (<c>Admin/Organization/DutyTypes</c> create): an invalid color is stored as the default <c>#6366f1</c> (silently,
/// that page shows no message either), a valid <c>#RRGGBB</c> is stored unchanged, and an empty one still defaults.
/// Real SQLite, so what is asserted is what the database holds.
///
/// R56 / M1: the create audit row keeps the typed color next to the stored one (<c>ColorInput</c>) whenever the two differ
/// (a rejected color is security-relevant; the details are JSON-serialized, so the text is inert). When the typed value
/// is exactly what was stored, the details are exactly what <c>50b849b</c> wrote.
/// </summary>
public sealed class ConfigOnDutyTypeColorTests : IDisposable
{
    private const string DefaultColor = "#6366f1";
    private const int CallerId = 42;

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<IAuditLogService> _audit = new();
    private string? _auditDetails;   // the `details` of the OnDutyTypeCreated audit row

    public ConfigOnDutyTypeColorTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _grants.Setup(g => g.HasGrantAsync(CallerId, "ManageOnDutyTypes")).ReturnsAsync(true);
        _audit.Setup(a => a.LogAsync("OnDutyTypeCreated", "OnDutyTypeConfig", It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback<string, string, int?, string, string?>((_, _, _, _, d) => _auditDetails = d)
            .Returns(Task.CompletedTask);
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    public static TheoryData<string> InvalidColors() => StoredColorPayloads.InvalidData();

    private ConfigModel BuildModel(string color)
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, _) => new LocalizedString(k, k));

        var model = new ConfigModel(loc.Object, _db, Mock.Of<ICompanyContext>(), _audit.Object,
            Mock.Of<IEmailConfigService>(), _grants.Object)
        {
            NameEn = "Guard",
            NameHe = "שומר",
            Icon = "shield",
            Color = color,
        };
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, CallerId.ToString(System.Globalization.CultureInfo.InvariantCulture)) }, "test"))
        };
        model.PageContext = new PageContext { HttpContext = httpContext };
        return model;
    }

    private async Task<string> StoredColorAsync()
    {
        _db.ChangeTracker.Clear();
        var stored = await _db.OnDutyTypeConfigs.IgnoreQueryFilters().SingleAsync(t => t.NameEn == "Guard");
        return stored.Color;
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task Create_InvalidColor_StoresTheDefault(string badColor)
    {
        var result = await BuildModel(badColor).OnPostAddOnDutyTypeAsync();

        result.Should().BeOfType<RedirectToPageResult>("an invalid color does not reject the type, as on the DutyTypes page");
        (await StoredColorAsync()).Should().Be(DefaultColor, "nothing but a strict #RRGGBB may reach the database");
    }

    [Theory]
    [InlineData("#A1B2C3", "#A1B2C3")]
    [InlineData("#a1b2c3", "#a1b2c3")]
    [InlineData("  #A1B2C3  ", "#A1B2C3")]
    [InlineData("", DefaultColor)]
    [InlineData("   ", DefaultColor)]
    public async Task Create_ValidOrEmptyColor_IsStoredAsBefore(string input, string expected)
    {
        var result = await BuildModel(input).OnPostAddOnDutyTypeAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        (await StoredColorAsync()).Should().Be(expected);
    }

    [Theory]
    [MemberData(nameof(InvalidColors))]
    public async Task Create_InvalidColor_AuditRowRecordsTheStoredColorAndTheTypedInput(string badColor)
    {
        await BuildModel(badColor).OnPostAddOnDutyTypeAsync();

        _auditDetails.Should().NotBeNull("the create path audits the new type");
        using var json = System.Text.Json.JsonDocument.Parse(_auditDetails!);
        json.RootElement.GetProperty("Color").GetString().Should().Be(DefaultColor, "the audit row records what was stored");
        json.RootElement.TryGetProperty("ColorInput", out var input).Should().BeTrue("the typed value differs from the stored one, so the details keep it");
        input.GetString().Should().Be(badColor, "the rejected input is kept exactly as bound (JSON-serialized, so it stays inert text)");
    }

    // R56 review minor 3a: the padded valid hex and the empty / whitespace inputs differ from what is stored too, so they keep the typed value.
    [Theory]
    [InlineData("  #A1B2C3  ", "#A1B2C3")]
    [InlineData("", DefaultColor)]
    [InlineData("   ", DefaultColor)]
    public async Task Create_PaddedOrEmptyColor_AuditRowKeepsTheTypedInput(string typed, string stored)
    {
        await BuildModel(typed).OnPostAddOnDutyTypeAsync();

        (await StoredColorAsync()).Should().Be(stored);
        _auditDetails.Should().NotBeNull("the create path audits the new type");
        using var json = System.Text.Json.JsonDocument.Parse(_auditDetails!);
        json.RootElement.GetProperty("Color").GetString().Should().Be(stored, "the audit row records what was stored");
        json.RootElement.TryGetProperty("ColorInput", out var input).Should().BeTrue("the typed value differs from the stored one, so the details keep it");
        input.GetString().Should().Be(typed, "the typed input is kept exactly as bound");
    }

    // R56 review minor 4: the expected details are a LITERAL string (the exact 50b849b shape: TypeValue, NameEn, NameHe, Icon, Color, in that order;
    // Hebrew escaped by the serializer), not one built from the same anonymous object the page uses, so a change of property order or names in
    // both page branches together would fail here. TypeValue is 2: the first custom type of an empty table (0 = Hakam, 1 = Lead).
    [Theory]
    [InlineData("#A1B2C3")]
    [InlineData("#a1b2c3")]
    public async Task Create_ValidColor_AuditDetailsAreExactlyWhatThePreviousRoundWrote(string color)
    {
        await BuildModel(color).OnPostAddOnDutyTypeAsync();

        _db.ChangeTracker.Clear();
        var stored = await _db.OnDutyTypeConfigs.IgnoreQueryFilters().SingleAsync(t => t.NameEn == "Guard");
        stored.TypeValue.Should().Be(2, "the literal below pins TypeValue 2");
        _auditDetails.Should().Be(
            "{\"TypeValue\":2,\"NameEn\":\"Guard\",\"NameHe\":\"\\u05E9\\u05D5\\u05DE\\u05E8\",\"Icon\":\"shield\",\"Color\":\"" + color + "\"}",
            "when the typed color is what was stored, the details keep the exact 50b849b shape (no ColorInput)");
        _auditDetails.Should().NotContain("ColorInput");
    }

    [Fact]
    public async Task Create_NullColor_AuditRowRecordsTheDefaultAndANullInput()
    {
        // The model binder turns a posted empty string into null even though the property is a non-nullable string.
        await BuildModel(null!).OnPostAddOnDutyTypeAsync();

        (await StoredColorAsync()).Should().Be(DefaultColor);
        using var json = System.Text.Json.JsonDocument.Parse(_auditDetails!);
        json.RootElement.GetProperty("Color").GetString().Should().Be(DefaultColor);
        json.RootElement.TryGetProperty("ColorInput", out var input).Should().BeTrue();
        input.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }
}
