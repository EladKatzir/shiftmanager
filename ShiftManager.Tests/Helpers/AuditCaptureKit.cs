using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services.Audit;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// PT-26 (B2): helpers of the catalog tests. A MODEL-ONLY context (a SQLite provider that never opens a connection) is enough to track
/// entities, change them and ask the capture engine what it would write; nothing here touches a database.
/// </summary>
internal static class AuditCaptureKit
{
    /// <summary>The tenant of the request in the catalog tests: different from every desk an entity names, so a wrong desk is visible.</summary>
    public const int Tenant = 9;

    /// <summary>The desk the entities of the catalog tests name.</summary>
    public const int Desk = 3;

    public const int EntityId = 41;
    public const int UserId = 7;

    public static readonly AuditActor Actor = new(UserId, "actor@test", "Actor Seven", "10.0.0.7", "UnitTest/1.0");

    /// <summary>A request whose user is signed in as <paramref name="userId"/> (a NameIdentifier claim), the way the cookie scheme builds it.</summary>
    public static Microsoft.AspNetCore.Http.DefaultHttpContext SignedIn(int userId, IServiceProvider? services = null)
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        if (services != null)
            http.RequestServices = services;
        var identity = new System.Security.Claims.ClaimsIdentity(
            new[] { new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
            authenticationType: "Test");
        http.User = new System.Security.Claims.ClaimsPrincipal(identity);
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.7");
        http.Request.Headers["User-Agent"] = "UnitTest/1.0";
        return http;
    }

    public static AppDbContext ModelOnlyContext()
        => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("DataSource=:memory:").Options, null);

    /// <summary>Creates an entity, runs <paramref name="init"/> on it, and attaches it as Unchanged (so a later property change makes it Modified).</summary>
    public static T Attach<T>(AppDbContext ctx, Action<T> init) where T : class, new()
    {
        var entity = new T();
        init(entity);
        ctx.Attach(entity);
        return entity;
    }

    /// <summary>What the engine would write for the pending changes of <paramref name="ctx"/>.</summary>
    public static List<AuditLog> Rows(AppDbContext ctx, int tenant = Tenant, Action<string, string>? dropped = null, AuditActor? actor = null)
    {
        var capture = AuditCaptureEngine.Capture(ctx.ChangeTracker);
        return AuditCaptureEngine.ToRows(capture, actor ?? Actor, () => tenant, DateTime.UtcNow, dropped);
    }

    public static AuditChangeModel Model(AuditLog row)
        => AuditChangeDetails.TryParse(row.Details) ?? throw new InvalidOperationException("Details is not a version-1 text: " + row.Details);

    /// <summary>Every text column of a row, joined: for "this text appears nowhere" assertions.</summary>
    public static string AllText(AuditLog row)
        => string.Join("\n", row.Action, row.EntityType, row.Description, row.Details, row.UserEmail, row.UserDisplayName, row.IpAddress, row.UserAgent);

    /// <summary>True when a JSON value is what a C# value is written as.</summary>
    public static bool JsonEquals(JsonElement actual, object? expected) => expected switch
    {
        null => actual.ValueKind == JsonValueKind.Null,
        string s => actual.ValueKind == JsonValueKind.String && actual.GetString() == s,
        bool b => actual.ValueKind == (b ? JsonValueKind.True : JsonValueKind.False),
        int i => actual.ValueKind == JsonValueKind.Number && actual.GetInt32() == i,
        Enum e => actual.ValueKind == JsonValueKind.String && actual.GetString() == e.ToString(),
        _ => throw new NotSupportedException("JsonEquals: " + expected.GetType().Name),
    };
}
