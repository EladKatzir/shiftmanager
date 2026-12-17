using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 sections 5.1 / 7.7 (F10 of the test review): the page, the drawer fragment and the CSV export resolve ONE query. Before the
/// redesign the CSV recomputed its default period without the page's <c>end &lt; start</c> clamp; now all three call one resolver, and this class
/// runs every case through all three handlers and compares the <see cref="FairnessQuery"/> each handed to the service plus the CSV header block.
/// The clock is UTC 2027-03-27 23:30 with +2 h, i.e. local Sunday 2027-03-28 01:30, where a UTC bug gives the week before.
/// </summary>
public sealed class AnalyticsQueryParityTests : IDisposable
{
    private readonly AnalyticsPageKit _kit = new();

    public AnalyticsQueryParityTests()
    {
        _kit.World.Hierarchy(1, name: "Mol1");
        _kit.World.JobType(1, "Alhut");
        _kit.World.JobType(7, "Seven", sortOrder: 1);
        _kit.World.Desk(10, "S");
        _kit.World.User(AnalyticsPageKit.ViewerId, 10, "Viewer", jobTypeId: 7);
        _kit.World.Save();
        _kit.Allow([1], [10]);
        _kit.JobTypeOptions = [new FairnessOption(1, "Alhut"), new FairnessOption(7, "Seven")];
    }

    public void Dispose() => _kit.Dispose();

    private sealed record Outcome(FairnessQuery Page, FairnessQuery Fragment, FairnessQuery Csv, string[] CsvHeader);

    private async Task<Outcome> RunAllAsync(string query)
    {
        var queries = new List<FairnessQuery>();
        string[] header = [];
        foreach (var handler in AnalyticsPageKit.Handlers)
        {
            _kit.Calls.Clear();
            var model = _kit.FakeModel(query, AnalyticsPageKit.EdgeClock);
            var result = await AnalyticsPageKit.RunAsync(model, handler);
            result.Should().NotBeOfType<ForbidResult>(handler);
            queries.Add(_kit.Calls.Single().Query);
            if (handler == "csv") header = HeaderBlock(AnalyticsPageKit.CsvLines(result));
        }
        return new Outcome(queries[0], queries[1], queries[2], header);
    }

    /// <summary>The header block of the CSV: every line before the first blank one.</summary>
    private static string[] HeaderBlock(string[] lines) => lines.TakeWhile(l => l.Length > 0).Where(l => !l.StartsWith("Generated,", StringComparison.Ordinal)).ToArray();

    private static void AllThreeEqual(Outcome o)
    {
        o.Fragment.Should().Be(o.Page, "the fragment resolves the same query as the page");
        o.Csv.Should().Be(o.Page, "the CSV resolves the same query as the page");
    }

    [Fact]
    public async Task A_ACustomRangeWhoseEndIsBeforeItsStart_IsOneDay_InAllThree()
    {
        var o = await RunAllAsync("tab=shifts&mol=1&from=2027-03-10&to=2027-03-01");

        AllThreeEqual(o);
        o.Page.Period.From.Should().Be(new DateOnly(2027, 3, 10));
        o.Page.Period.To.Should().Be(new DateOnly(2027, 3, 10));
        o.CsvHeader.Should().Contain("Period,2027-03-10,2027-03-10");
    }

    [Fact]
    public async Task B_AHalfYearRange_IsCappedTo92Days_InAllThree()
    {
        var o = await RunAllAsync("tab=shifts&mol=1&from=2027-01-01&to=2027-06-30");

        AllThreeEqual(o);
        o.Page.Period.To.Should().Be(new DateOnly(2027, 4, 2));
        o.Page.Period.WasCapped.Should().BeTrue();
        o.CsvHeader.Should().Contain("Period,2027-01-01,2027-04-02");
    }

    [Fact]
    public async Task C_AMonthEarlierAndA93DayCustomCompare_ResolveAndCapAlike_InAllThree()
    {
        var month = await RunAllAsync("tab=shifts&mol=1&period=custom&from=2027-03-01&to=2027-03-31&cmp=month");
        var custom = await RunAllAsync("tab=shifts&mol=1&period=custom&from=2027-03-01&to=2027-03-31&cmp=custom&cmpFrom=2026-10-01&cmpTo=2027-01-01");

        AllThreeEqual(month);
        AllThreeEqual(custom);
        month.Page.Compare!.From.Should().Be(new DateOnly(2027, 2, 1));
        month.Page.Compare.To.Should().Be(new DateOnly(2027, 2, 28));
        custom.Page.Compare!.To.Should().Be(new DateOnly(2026, 12, 31), "93 days are cut to 92");
        custom.Page.Compare.WasCapped.Should().BeTrue();
        month.CsvHeader.Should().Contain("Compare,2027-02-01,2027-02-28");
        custom.CsvHeader.Should().Contain("Compare,2026-10-01,2026-12-31");
    }

    [Fact]
    public async Task D_NoJobType_UsesTheViewersOwnJobType_InAllThree()
    {
        var o = await RunAllAsync("tab=shifts&mol=1");

        AllThreeEqual(o);
        o.Page.JobTypeId.Should().Be(7, "the viewer's own job type is offered by the molecule");
        o.CsvHeader.Should().Contain("Job type,\"Seven\"");
    }

    [Fact]
    public async Task E_DesksModeAndEqualShare_AreTheSame_InAllThree()
    {
        var o = await RunAllAsync("tab=shifts&mol=1&rows=desks&basis=equalshare");

        AllThreeEqual(o);
        o.Page.Rows.Should().Be(FairnessRowsMode.Desks);
        o.Page.Basis.Should().Be(FairnessBasis.EqualShare);
        o.CsvHeader.Should().Contain("Rows,Desks");
    }

    [Fact]
    public async Task F_AWeekWithoutFrom_StartsOnTheLocalSunday_NotTheUtcOne()
    {
        var o = await RunAllAsync("tab=shifts&mol=1&period=week");

        AllThreeEqual(o);
        o.Page.Period.From.Should().Be(new DateOnly(2027, 3, 28), "UTC is still Saturday 27 March; the server's local date is Sunday 28 March");
        o.Page.Period.To.Should().Be(new DateOnly(2027, 4, 3));
        o.CsvHeader.Should().Contain("Period,2027-03-28,2027-04-03");
    }

    [Fact]
    public async Task G_TheSameWeekWithThePreviousComparison_IsTheWeekBefore()
    {
        var o = await RunAllAsync("tab=shifts&mol=1&period=week&cmp=prev");

        AllThreeEqual(o);
        o.Page.Compare!.From.Should().Be(new DateOnly(2027, 3, 21));
        o.Page.Compare.To.Should().Be(new DateOnly(2027, 3, 27));
        o.CsvHeader.Should().Contain("Compare,2027-03-21,2027-03-27");
    }
}
