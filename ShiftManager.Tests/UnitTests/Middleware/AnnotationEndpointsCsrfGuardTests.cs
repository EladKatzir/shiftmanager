using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftManager.Data;
using ShiftManager.Middleware;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using System.Security.Claims;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Middleware;

/// <summary>
/// FX-FINAL (final client review, "cannot verify"): the CSRF barrier of every <c>/Api/Calendar/Annotations/*</c> endpoint is the
/// <c>X-Requested-With</c> check of <see cref="ApiAuthenticationMiddleware"/> (the pages carry <c>[IgnoreAntiforgeryToken]</c> and rely
/// on it). The check is by path prefix (<c>/Api/Calendar</c>), so a new endpoint is covered by default; this pins it for EVERY page
/// that exists under <c>Pages/Api/Calendar/Annotations</c> (the <c>Draft</c> folder included), so an endpoint moved out of the prefix, or
/// a middleware change that narrows it, fails here instead of leaving a cookie-authenticated POST open to a cross-site form.
/// The browser scripts that post to these endpoints all send the header (they are listed by the Node tests of each script).
/// </summary>
public sealed class AnnotationEndpointsCsrfGuardTests
{
    private static readonly string[] KnownEndpoints =
    {
        "/Api/Calendar/Annotations/FreeText", "/Api/Calendar/Annotations/NoteRestore", "/Api/Calendar/Annotations/Notify"
    };

    private sealed class NoopQueue : IBackgroundTaskQueue
    {
        public bool Enqueue(BackgroundTask workItem) => true;
        public Task<bool> EnqueueAsync(BackgroundTask workItem, CancellationToken ct = default) => Task.FromResult(true);
        public System.Threading.Channels.ChannelReader<BackgroundTask> Reader
            => System.Threading.Channels.Channel.CreateUnbounded<BackgroundTask>().Reader;
    }

    /// <summary>The route of every Razor page under Pages/Api/Calendar/Annotations, e.g. <c>/Api/Calendar/Annotations/Draft/FreeText</c>.</summary>
    public static IEnumerable<object[]> EndpointPaths()
    {
        var root = Path.Combine(CssTestHelpers.LocateRepoRoot(), "Pages", "Api", "Calendar", "Annotations");
        foreach (var file in Directory.EnumerateFiles(root, "*.cshtml", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            yield return new object[] { "/Api/Calendar/Annotations/" + relative[..^".cshtml".Length] };
        }
    }

    private static async Task<(DefaultHttpContext Context, bool NextCalled)> RunAsync(string method, string path, bool signedIn, bool header)
    {
        var nextCalled = false;
        var middleware = new ApiAuthenticationMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            NullLogger<ApiAuthenticationMiddleware>.Instance, new NoopQueue());

        var connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        connection.Open();
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();

        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.Method = method;
        if (signedIn)
            context.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "5") }, "cookie"));
        if (header) context.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
        context.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(context, db);
        return (context, nextCalled);
    }

    [Fact]
    public void TheEndpointListIsNotVacuous()
    {
        var paths = EndpointPaths().Select(p => (string)p[0]).ToList();
        paths.Count.Should().BeGreaterThan(20, "the annotation endpoints are found on disk");
        paths.Should().Contain(KnownEndpoints);
        paths.Should().Contain(p => p.Contains("/Annotations/Draft/"), "the Draft folder is walked too");
    }

    [Theory]
    [MemberData(nameof(EndpointPaths))]
    public async Task ASignedInPost_WithoutTheHeader_IsRefused_AndNeverReachesThePage(string path)
    {
        var (context, nextCalled) = await RunAsync("POST", path, signedIn: true, header: false);
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden, path);
        nextCalled.Should().BeFalse(path);
    }

    [Theory]
    [MemberData(nameof(EndpointPaths))]
    public async Task ASignedInPost_WithTheHeader_ReachesThePage(string path)
    {
        var (context, nextCalled) = await RunAsync("POST", path, signedIn: true, header: true);
        nextCalled.Should().BeTrue(path);
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK, path);
    }

    [Theory]
    [MemberData(nameof(EndpointPaths))]
    public async Task AGet_NeedsNoHeader(string path)
    {
        var (_, nextCalled) = await RunAsync("GET", path, signedIn: true, header: false);
        nextCalled.Should().BeTrue(path + ": a read is not a state change, the header guard is for POST/PUT/DELETE");
    }

    [Theory]
    [MemberData(nameof(EndpointPaths))]
    public async Task APostFromNobody_Is401_NotForwarded(string path)
    {
        var (context, nextCalled) = await RunAsync("POST", path, signedIn: false, header: true);
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized, path);
        nextCalled.Should().BeFalse(path);
    }
}
