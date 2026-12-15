using FluentAssertions;
using Xunit;
using ShiftManager.Models.Navigation;
using ShiftManager.Services.Navigation;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.SidebarRuleWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-20 fix round 1 (M-4): the rule list shows "covers N people" for EVERY rule, and asking <c>CountCoveredUsersAsync</c> once per
/// rule cost one query per rule on every editor GET. <c>CountCoveredUsersForRulesAsync</c> answers for all the rules with ONE SQL
/// command and gives, rule by rule, exactly what <c>CountCoveredUsersAsync</c> gives (same matching rule: a null filter is "all",
/// a non-null filter equals the person's home value, a person without that value is never matched by it; active people of every
/// desk; the viewed desk is irrelevant).
/// </summary>
public sealed class SidebarRuleCoverageBatchTests : IAsyncLifetime
{
    private W _w = null!;

    public async Task InitializeAsync()
    {
        _w = await W.CreateAsync();
        // role x job x desk spread, an inactive person and a person with nothing set
        await _w.AddUserAsync(W.DeskAlhut, 5, 7);
        await _w.AddUserAsync(W.DeskAlhut, 5, 7);
        await _w.AddUserAsync(W.DeskAlhut, 5, null);
        await _w.AddUserAsync(W.DeskTzafona, 5, 7);
        await _w.AddUserAsync(W.DeskTzafona, 6, 7);
        await _w.AddUserAsync(W.DeskDror, 5, 8);
        await _w.AddUserAsync(W.DeskDror, null, null);
        await _w.AddUserAsync(W.DeskAlhut, 5, 7, active: false);
        _w.ViewedDesk = W.DeskDror; // the viewed desk must not matter
        _w.Counter.Reset();
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private static SidebarHideRule Rule(int id, int? role, int? job, int? molecule, int? desk) =>
        new() { Id = id, Name = "r" + id, RoleTemplateId = role, JobTypeId = job, MoleculeId = molecule, DeskCompanyId = desk };

    private static List<SidebarHideRule> SomeRules() => new()
    {
        Rule(1, null, null, null, null),            // everybody active
        Rule(2, 5, null, null, null),
        Rule(3, 5, 7, null, null),
        Rule(4, null, null, W.MoleculeNorth, null),
        Rule(5, null, 7, W.MoleculeNorth, W.DeskTzafona),
        Rule(6, 6, null, W.MoleculeSouth, null),   // matches nobody
        Rule(7, 999, null, null, null),            // a dangling id matches nobody
        Rule(8, null, null, null, W.DeskDror),
    };

    [Fact]
    public async Task TheBatch_GivesEachRulesOwnCount_InOrder()
    {
        var svc = _w.NewService();
        var rules = SomeRules();

        var counts = await svc.CountCoveredUsersForRulesAsync(rules);

        var expected = new List<int>();
        foreach (var rule in rules) expected.Add(await svc.CountCoveredUsersAsync(rule));
        counts.Should().Equal(expected);
        counts.Should().Equal(7, 5, 3, 5, 2, 0, 0, 2); // the hand-checked values of the world above (inactive person excluded)
    }

    [Fact]
    public async Task TheBatch_SendsOneSqlCommand_HoweverManyRules()
    {
        var svc = _w.NewService();

        await svc.CountCoveredUsersForRulesAsync(SomeRules());
        _w.Counter.Commands.Should().HaveCount(1, "one query for the whole list");

        _w.Counter.Reset();
        var many = Enumerable.Range(1, 60).Select(i => Rule(i, i % 2 == 0 ? 5 : null, null, null, null)).ToList();
        await svc.CountCoveredUsersForRulesAsync(many);
        _w.Counter.Commands.Should().HaveCount(1);
    }

    [Fact]
    public async Task NoRules_NoQuery_NoCounts()
    {
        var counts = await _w.NewService().CountCoveredUsersForRulesAsync(new List<SidebarHideRule>());

        counts.Should().BeEmpty();
        _w.Counter.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task TheBatch_IsReadOnly_AndAskedOfNothingButUsersAndDesks()
    {
        await _w.NewService().CountCoveredUsersForRulesAsync(SomeRules());

        _w.Counter.Commands.Should().OnlyContain(sql => sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase));
        _w.Db.ChangeTracker.HasChanges().Should().BeFalse();
    }
}
