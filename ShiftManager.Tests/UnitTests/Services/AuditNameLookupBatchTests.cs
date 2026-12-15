using FluentAssertions;
using Microsoft.Extensions.Logging;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-23: the batch form of the write-time name lookup, for a site that writes one audit row per item of a loop (the
/// cross-company leave cascade writes one per sibling): the names of ALL the people and ALL the desks come from one query each,
/// before the loop, so the audit text never costs a query per iteration. Same text as the single lookups, same never-throws rule.
/// </summary>
public sealed class AuditNameLookupBatchTests : IAsyncLifetime
{
    private AuditPagesWorld _w = null!;

    public async Task InitializeAsync() => _w = await AuditPagesWorld.CreateAsync();

    public async Task DisposeAsync() => await _w.DisposeAsync();

    [Fact]
    public async Task ManyPeopleAndManyDesks_AreNamedWithOneQueryEach()
    {
        _w.Counter.Reset();

        var people = await AuditNameLookup.PeopleAsync(_w.Db, new[] { 10, 20, 10, 999 });
        var desks = await AuditNameLookup.DesksAsync(_w.Db, new[] { 1, 2, 1, 77 });

        people.Should().Equal(new Dictionary<int, string>
        {
            [10] = "Alef Active (10)", [20] = "Gimel Other (20)", [999] = "#999 (deleted)"
        });
        desks.Should().Equal(new Dictionary<int, string>
        {
            [1] = "Desk One (1)", [2] = "Desk Two (2)", [77] = "#77 (deleted)"
        });
        _w.Counter.Commands.Should().HaveCount(2, "one batched read for the people and one for the desks, however many ids");
    }

    [Fact]
    public async Task NoIds_CostNoQuery()
    {
        _w.Counter.Reset();

        (await AuditNameLookup.PeopleAsync(_w.Db, Array.Empty<int>())).Should().BeEmpty();
        (await AuditNameLookup.DesksAsync(_w.Db, Array.Empty<int>())).Should().BeEmpty();

        _w.Counter.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task AContextThatFails_NeverThrows_ReturnsTheBareIds_AndLogsAWarning()
    {
        await _w.Db.DisposeAsync();
        var log = new CapturingLogger();

        var people = await AuditNameLookup.PeopleAsync(_w.Db, new[] { 10, 20 }, log);
        var desks = await AuditNameLookup.DesksAsync(_w.Db, new[] { 1 }, log);

        people.Should().Equal(new Dictionary<int, string> { [10] = "#10", [20] = "#20" });
        desks.Should().Equal(new Dictionary<int, string> { [1] = "#1" });
        log.Levels.Should().Contain(LogLevel.Warning);
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<LogLevel> Levels { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Levels.Add(logLevel);
    }
}
