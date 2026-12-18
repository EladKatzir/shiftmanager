using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Navigation;
using ShiftManager.Services;
using ShiftManager.Services.Navigation;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-19: a small real-SQLite world for the sidebar-rule tests. Real SQLite, not the in-memory provider, because the subject
/// is a query that runs through the tenant filter of <see cref="AppUser"/> (<c>IgnoreQueryFilters</c>) and counts the SQL it
/// sends. The context carries the tenant filters (a resolver is present) and an <see cref="AnnotationQueryCounter"/> (the same
/// interceptor ANN-PERF used for the calendar render; it records every command whatever the table).
///
/// <para><b>The world.</b> Three desks - 1 "Alhut" and 2 "Tzafona" in molecule 10, 3 "Dror" in molecule 20 - and the helpers
/// <see cref="AddUserAsync"/> / <see cref="AddRuleAsync"/> to build exactly the people and rules a test needs. Foreign keys are
/// off by default (the <c>MultiCompanyTenantIsolationTests</c> pattern): role templates, job types and molecules are plain ids,
/// so a test does not seed a Project/Area chain it never reads.</para>
///
/// <para><b>Viewed desk.</b> <see cref="ViewedDesk"/> is what the mocked <c>ITenantResolver.GetCurrentTenantId()</c> returns, i.e.
/// the desk the desk switcher shows; the context's tenant filters follow it. The sidebar rules always match on the HOME desk
/// (Q4 = A), so tests move this value while a user's home desk stays put.</para>
/// </summary>
public sealed class SidebarRuleWorld : IAsyncDisposable
{
    public const int DeskAlhut = 1;
    public const int DeskTzafona = 2;
    public const int DeskDror = 3;
    public const int MoleculeNorth = 10;
    public const int MoleculeSouth = 20;

    private readonly SqliteConnection _connection;
    private int _nextUserId = 100;

    public AppDbContext Db { get; }

    public AnnotationQueryCounter Counter { get; } = new();

    /// <summary>The desk the tenant resolver reports as the viewed desk (the desk switcher's choice); moves the tenant filters.</summary>
    public int ViewedDesk { get; set; } = DeskAlhut;

    private SidebarRuleWorld()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();

        var resolver = new Mock<ITenantResolver>();
        resolver.Setup(r => r.GetCurrentTenantId()).Returns(() => ViewedDesk);
        resolver.Setup(r => r.HasTenant()).Returns(true);

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).AddInterceptors(Counter).Options;
        Db = new AppDbContext(options, resolver.Object);
    }

    public static async Task<SidebarRuleWorld> CreateAsync(bool foreignKeys = false)
    {
        var world = new SidebarRuleWorld();
        await SchemaTemplate.EnsureCreatedAsync(world.Db);
        world.Db.Companies.AddRange(
            new Company { Id = DeskAlhut, Name = "Alhut", Slug = "alhut", MoleculeId = MoleculeNorth },
            new Company { Id = DeskTzafona, Name = "Tzafona", Slug = "tzafona", MoleculeId = MoleculeNorth },
            new Company { Id = DeskDror, Name = "Dror", Slug = "dror", MoleculeId = MoleculeSouth });
        await world.Db.SaveChangesAsync();
        world.Db.ChangeTracker.Clear();
        if (foreignKeys) await world.Db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;"); // after the seed: the desks name molecules that are not rows here
        world.Counter.Reset();
        return world;
    }

    public async Task<AppUser> AddUserAsync(int deskId, int? roleTemplateId, int? jobTypeId, bool active = true)
    {
        var id = _nextUserId++;
        var user = new AppUser
        {
            Id = id,
            CompanyId = deskId,
            Email = string.Create(CultureInfo.InvariantCulture, $"u{id}@sidebar.test"),
            DisplayName = string.Create(CultureInfo.InvariantCulture, $"User {id}"),
            RoleTemplateId = roleTemplateId,
            JobTypeId = jobTypeId,
            IsActive = active,
        };
        Db.Users.Add(user);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return user;
    }

    public async Task<SidebarHideRule> AddRuleAsync(string name, int? roleTemplateId, int? jobTypeId, int? moleculeId, int? deskId, params string[] navKeys)
    {
        var stamp = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
        var rule = new SidebarHideRule
        {
            Name = name,
            RoleTemplateId = roleTemplateId,
            JobTypeId = jobTypeId,
            MoleculeId = moleculeId,
            DeskCompanyId = deskId,
            CreatedAt = stamp,
            UpdatedAt = stamp,
            Items = navKeys.Select(k => new SidebarHideRuleItem { NavKey = k }).ToList(),
        };
        Db.SidebarHideRules.Add(rule);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return rule;
    }

    public SidebarRuleService NewService(ILogger<SidebarRuleService>? logger = null) =>
        new(Db, logger ?? NullLogger<SidebarRuleService>.Instance);

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
