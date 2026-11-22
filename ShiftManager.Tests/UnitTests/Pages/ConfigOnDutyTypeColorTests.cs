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
/// </summary>
public sealed class ConfigOnDutyTypeColorTests : IDisposable
{
    private const string DefaultColor = "#6366f1";
    private const int CallerId = 42;

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<IAuditLogService> _audit = new();

    public ConfigOnDutyTypeColorTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _grants.Setup(g => g.HasGrantAsync(CallerId, "ManageOnDutyTypes")).ReturnsAsync(true);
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

    [Fact]
    public async Task Create_InvalidColor_AuditRowRecordsTheStoredColor_NotTheRejectedInput()
    {
        string? details = null;
        _audit.Setup(a => a.LogAsync("OnDutyTypeCreated", "OnDutyTypeConfig", It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback<string, string, int?, string, string?>((_, _, _, _, d) => details = d)
            .Returns(Task.CompletedTask);

        await BuildModel("red; outline: 4px dashed " + StoredColorPayloads.Marker).OnPostAddOnDutyTypeAsync();

        details.Should().NotBeNull("the create path audits the new type");
        details.Should().Contain(DefaultColor, "the audit row records what was stored");
        details.Should().NotContain(StoredColorPayloads.Marker, "the rejected input is not echoed into the audit details");
    }
}
