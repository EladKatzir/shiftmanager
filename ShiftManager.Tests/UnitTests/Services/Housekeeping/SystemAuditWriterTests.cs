using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Housekeeping;

/// <summary>PT-27/28/30 + PT-29: a background job's audit row has no request and no tenant, so it is filed under the lowest desk id.</summary>
public sealed class SystemAuditWriterTests : IAsyncLifetime
{
    private HousekeepingWorld _w = null!;

    public async Task InitializeAsync() => _w = await HousekeepingWorld.CreateAsync();

    public async Task DisposeAsync() => await _w.DisposeAsync();

    [Fact]
    public async Task TheRowIsFiledUnderTheLowestDeskId_AsASystemAction()
    {
        _w.Execute("DELETE FROM Companies");
        _w.Execute("INSERT INTO Companies (Id, Name, SortOrder, IsHeadquarters) VALUES (9, 'Nine', 0, 0), (4, 'Four', 0, 0), (6, 'Six', 0, 0)");

        var written = await _w.NewAuditWriter().WriteAsync(new AuditEntry("HousekeepingRun", "Housekeeping", null, "text", "details"));

        written.Should().BeTrue();
        var row = (await _w.AuditRowsAsync("HousekeepingRun")).Should().ContainSingle().Subject;
        row.CompanyId.Should().Be(4);
        row.UserId.Should().BeNull();
        row.UserEmail.Should().Be("System");
        row.Description.Should().Be("text");
        row.Details.Should().Be("details");
    }

    [Fact]
    public async Task ADeskInTheEntry_IsIgnored_ARowIsNeverFiledUnderADeskTheJobDidNotChoose()
    {
        var other = _w.DeskId + 50;
        _w.Execute($"INSERT INTO Companies (Id, Name, SortOrder, IsHeadquarters) VALUES ({other}, 'Other', 0, 0)");

        await _w.NewAuditWriter().WriteAsync(new AuditEntry("HousekeepingRun", "Housekeeping", null, "text", CompanyId: other));

        (await _w.AuditRowsAsync("HousekeepingRun")).Single().CompanyId.Should().Be(_w.DeskId);
    }

    [Fact]
    public async Task WithNoDeskAtAll_NothingIsWritten_AndNothingThrows()
    {
        _w.Execute("DELETE FROM Companies");

        var written = await _w.NewAuditWriter().WriteAsync(new AuditEntry("HousekeepingRun", "Housekeeping", null, "text"));

        written.Should().BeFalse();
        (await _w.AuditRowsAsync("HousekeepingRun")).Should().BeEmpty();
    }

    [Fact]
    public async Task AFailingAuditService_IsSwallowed_TheJobCarriesOn()
    {
        var world = await HousekeepingWorld.CreateAsync(configure: s => s.AddScoped<IAuditLogService>(_ => throw new InvalidOperationException("audit is down")));
        try
        {
            var written = await world.NewAuditWriter().WriteAsync(new AuditEntry("HousekeepingRun", "Housekeeping", null, "text"));

            written.Should().BeFalse();
        }
        finally
        {
            await world.DisposeAsync();
        }
    }
}
