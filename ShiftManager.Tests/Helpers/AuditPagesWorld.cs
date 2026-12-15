using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin;
using ShiftManager.Pages.Owner.Hub;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-24: a real-SQLite world for the two audit pages (the desk page <see cref="AuditLogModel"/> and the Owner search
/// <see cref="AuditSearchModel"/>): two desks, an active and an inactive person on desk 1, one person on desk 2, and a
/// <see cref="AnnotationQueryCounter"/> on the context so a test can count the SQL a page sends. The context is tenant-aware
/// (desk 1), so the desk page sees only desk 1's rows while the Owner search sees all of them.
/// </summary>
public sealed class AuditPagesWorld : IAsyncDisposable
{
    public const int ActiveUser = 10;
    public const int InactiveUser = 11;
    public const int OtherDeskUser = 20;
    public const int NamedInstance = 100;

    private readonly SqliteConnection _connection;

    private AuditPagesWorld(SqliteConnection connection, AppDbContext db, AnnotationQueryCounter counter, TestTenant tenant)
    {
        _connection = connection;
        Db = db;
        Counter = counter;
        Tenant = tenant;
    }

    public AppDbContext Db { get; }
    public AnnotationQueryCounter Counter { get; }
    public TestTenant Tenant { get; }

    public static async Task<AuditPagesWorld> CreateAsync()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var counter = new AnnotationQueryCounter();
        var tenant = new TestTenant { Id = 1 };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).AddInterceptors(counter).Options;
        var db = new AppDbContext(options, tenant);
        await db.Database.EnsureCreatedAsync();

        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        db.Molecules.Add(new Molecule { Id = 1, AreaId = 1, Name = "M", DisplayName = "M", Type = MoleculeType.Workforce });
        db.Companies.AddRange(
            new Company { Id = 1, Name = "Desk One", Slug = "d1", DisplayName = "Desk One", MoleculeId = 1 },
            new Company { Id = 2, Name = "Desk Two", Slug = "d2", DisplayName = "Desk Two", MoleculeId = 1 });
        db.Users.AddRange(
            new AppUser { Id = ActiveUser, Email = "active@test", DisplayName = "Alef Active", CompanyId = 1, IsActive = true },
            new AppUser { Id = InactiveUser, Email = "inactive@test", DisplayName = "Bet Inactive", CompanyId = 1, IsActive = false },
            new AppUser { Id = OtherDeskUser, Email = "other@test", DisplayName = "Gimel Other", CompanyId = 2, IsActive = true });
        db.ShiftTypes.Add(new ShiftType { Id = 5, Key = ShiftType.KEY_NIGHT, Start = new TimeOnly(22, 0), End = new TimeOnly(6, 0), MoleculeId = 1, CompanyId = 1 });
        db.ShiftInstances.Add(new ShiftInstance { Id = NamedInstance, CompanyId = 1, ShiftTypeId = 5, WorkDate = new DateOnly(2026, 12, 15), Name = "Named Shift", StaffingRequired = 1 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new AuditPagesWorld(connection, db, counter, tenant);
    }

    /// <summary>Adds one audit row. <paramref name="at"/> is the stored (UTC) timestamp.</summary>
    public async Task<AuditLog> AddAuditAsync(
        int companyId = 1,
        string description = "Did a thing",
        string action = "TestAction",
        string entityType = "TestEntity",
        string userDisplayName = "Alef Active",
        string userEmail = "active@test",
        int? userId = ActiveUser,
        string? details = null,
        string ipAddress = "10.0.0.1",
        DateTime? at = null)
    {
        var row = new AuditLog
        {
            CompanyId = companyId,
            UserId = userId,
            UserEmail = userEmail,
            UserDisplayName = userDisplayName,
            Action = action,
            EntityType = entityType,
            EntityId = 1,
            Description = description,
            Details = details,
            IpAddress = ipAddress,
            Timestamp = at ?? new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc)
        };
        Db.AuditLogs.Add(row);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return row;
    }

    public AuditLogModel AdminPage()
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns((string name) => new LocalizedString(name, name));
        return new AuditLogModel(localizer.Object, Db, Tenant, NullLogger<AuditLogModel>.Instance, Mock.Of<ICompanyCacheService>());
    }

    public AuditSearchModel SearchPage() => new(Db, NullLogger<AuditSearchModel>.Instance);

    /// <summary>The CSV a page's export handler returned, as text (the UTF-8 BOM removed) and as parsed rows.</summary>
    public static (string Text, List<List<string>> Rows) CsvOf(IActionResult result)
    {
        var file = result.Should().BeOfType<FileContentResult>("the export handler answers a CSV file").Subject;
        var text = Encoding.UTF8.GetString(file.FileContents).TrimStart('﻿');
        return (text, ParseCsv(text));
    }

    /// <summary>A small RFC 4180 reader: quoted fields, doubled quotes, commas and line breaks inside quotes.</summary>
    public static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') inQuotes = false;
                else field.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n') { row.Add(field.ToString()); field.Clear(); rows.Add(row); row = new List<string>(); }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    public sealed class TestTenant : ITenantResolver
    {
        public int Id;
        public int GetCurrentTenantId() => Id;
        public void SetCurrentTenantId(int companyId) => Id = companyId;
        public bool HasTenant() => true;
        public int? GetDirectorSelectedMoleculeId() => null;
    }
}
