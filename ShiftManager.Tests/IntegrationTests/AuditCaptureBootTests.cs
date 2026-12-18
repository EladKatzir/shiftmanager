using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services.Audit;

namespace ShiftManager.Tests.IntegrationTests;

/// <summary>
/// PT-26 / B2: what only a boot of the real app (Program.cs) can prove about the automatic audit capture: every piece is registered with resolvable
/// dependencies, the interceptor is attached to the application's own DbContext, and a save made on behalf of a signed-in person leaves an
/// <c>Auto:</c> audit row through the real container, interceptors and database schema.
/// </summary>
public sealed class AuditCaptureBootTests : IClassFixture<ServerBootSmokeTests.SmokeTestFactory>
{
    private readonly ServerBootSmokeTests.SmokeTestFactory _factory;

    public AuditCaptureBootTests(ServerBootSmokeTests.SmokeTestFactory factory) => _factory = factory;

    [Fact]
    public void TheSwitch_TheInterceptor_TheFlagSource_TheRefresherAndTheBulkScope_AreRegistered()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;

        var concrete = sp.GetRequiredService<AuditCaptureSwitch>();
        sp.GetRequiredService<IAuditCaptureSwitch>().Should().BeSameAs(concrete, "the interceptor and the refresher must share ONE switch");
        sp.GetRequiredService<IAuditCaptureFlagSource>().Should().BeOfType<DbAuditCaptureFlagSource>();
        sp.GetRequiredService<AuditChangeCaptureInterceptor>().Should().BeSameAs(sp.GetRequiredService<AuditChangeCaptureInterceptor>(), "a singleton");
        sp.GetRequiredService<IAuditBulkScope>().Should().BeOfType<AuditBulkScope>();
        _factory.Services.GetServices<IHostedService>().OfType<AuditCaptureSwitchRefresher>().Should().ContainSingle();
    }

    [Fact]
    public async Task ASignedInSave_LeavesAnAutoRow_ThroughTheRealContainerAndInterceptors()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();

        // The owner the boot seeded is the signed-in person; the desk it works on is created here when the fresh database has none.
        var owner = await db.Users.IgnoreQueryFilters().AsNoTracking().OrderBy(u => u.Id).FirstAsync();
        var desk = await db.Companies.IgnoreQueryFilters().OrderBy(c => c.Id).FirstOrDefaultAsync();
        if (desk == null)
        {
            var project = new Project { Name = "BootAudit", DisplayName = "BootAudit" };
            var area = new Area { Project = project, Name = "BootAudit", DisplayName = "BootAudit" };
            var molecule = new Molecule { Area = area, Name = "BootAudit", DisplayName = "BootAudit", Type = MoleculeType.Workforce };
            desk = new Company { Name = "BootAudit", Slug = "bootaudit", DisplayName = "BootAudit", Molecule = molecule };
            db.Companies.Add(desk);
            await db.SaveChangesAsync();   // no signed-in request yet: not captured
        }
        var moleculeId = desk.MoleculeId;

        var http = new DefaultHttpContext { RequestServices = sp };
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, owner.Id.ToString()) }, "Test"));
        sp.GetRequiredService<IHttpContextAccessor>().HttpContext = http;

        var type = new ShiftType
        {
            Key = "BOOT_AUDIT", Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0), CompanyId = desk.Id, MoleculeId = moleculeId, RowColor = "#112233",
        };
        db.ShiftTypes.Add(type);
        await db.SaveChangesAsync();
        type.RowColor = "#445566";
        await db.SaveChangesAsync();

        var rows = await db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Action.StartsWith("Auto:ShiftType")).OrderBy(a => a.Id).ToListAsync();
        rows.Select(r => r.Action).Should().Equal("Auto:ShiftType:Added", "Auto:ShiftType:Modified");
        rows[1].EntityId.Should().Be(type.Id);
        rows[1].UserId.Should().Be(owner.Id);
        rows[1].CompanyId.Should().Be(desk.Id);
        rows[1].Details.Should().Contain("\"changed\":[\"RowColor\"]");
        rows[1].Description.Should().NotContain("#445566");

        // The same save without a signed-in request (a seeder, a hosted job) writes nothing.
        sp.GetRequiredService<IHttpContextAccessor>().HttpContext = null;
        type.RowColor = "#778899";
        await db.SaveChangesAsync();
        (await db.AuditLogs.IgnoreQueryFilters().AsNoTracking().CountAsync(a => a.Action.StartsWith("Auto:ShiftType"))).Should().Be(2);
    }
}
