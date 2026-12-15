using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ShiftManager.Models;
using ShiftManager.Models.Navigation;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.SidebarRuleWorld;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-19: the shape of the two sidebar-rule tables. They are GLOBAL (not <see cref="IBelongsToCompany"/>, no tenant filter: a rule
/// covers people of every desk and is read for any viewed desk), the four filter columns are plain nullable integers with NO
/// foreign key (a deleted role template/job type/molecule/desk must neither block the delete nor silently widen a rule to "all":
/// a <c>SetNull</c> key would turn the filter into "all", a <c>Restrict</c> key would block the existing delete flows), and an item
/// belongs to its rule with a cascade (deleting a rule takes its items).
/// </summary>
public sealed class SidebarHideRuleSchemaTests : IAsyncLifetime
{
    private W _w = null!;

    public async Task InitializeAsync() => _w = await W.CreateAsync(foreignKeys: true);

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private IEntityType Rule => _w.Db.Model.FindEntityType(typeof(SidebarHideRule))!;

    private IEntityType Item => _w.Db.Model.FindEntityType(typeof(SidebarHideRuleItem))!;

    [Fact]
    public void BothEntities_AreInTheModel_AsTablesOfTheDecidedNames()
    {
        Rule.Should().NotBeNull();
        Item.Should().NotBeNull();
        Rule.GetTableName().Should().Be("SidebarHideRules");
        Item.GetTableName().Should().Be("SidebarHideRuleItems");
    }

    [Fact]
    public void TheEntities_AreGlobal_NoCompanyInterfaceAndNoTenantFilter()
    {
        typeof(IBelongsToCompany).IsAssignableFrom(typeof(SidebarHideRule)).Should().BeFalse();
        typeof(IBelongsToCompany).IsAssignableFrom(typeof(SidebarHideRuleItem)).Should().BeFalse();
        Rule.GetQueryFilter().Should().BeNull();
        Item.GetQueryFilter().Should().BeNull();
        Rule.FindProperty("CompanyId").Should().BeNull();
    }

    [Fact]
    public void TheRule_HasNoForeignKeyAtAll_TheFourFilterColumnsAreNullableIntegers()
    {
        Rule.GetForeignKeys().Should().BeEmpty("a filter id is a plain value: a deleted target must not cascade, block or null a rule");
        foreach (var column in new[] { "RoleTemplateId", "JobTypeId", "MoleculeId", "DeskCompanyId", "CreatedByUserId" })
        {
            var p = Rule.FindProperty(column);
            p.Should().NotBeNull(column);
            p!.ClrType.Should().Be(typeof(int?), column);
            p.IsNullable.Should().BeTrue(column);
        }
        Rule.FindProperty("Name")!.GetMaxLength().Should().Be(120);
        Rule.FindProperty("Name")!.IsNullable.Should().BeFalse();
    }

    [Fact]
    public void TheItem_BelongsToItsRule_WithACascade_AndTheKeyIs128Characters()
    {
        var fk = Item.GetForeignKeys().Should().ContainSingle().Which;
        fk.PrincipalEntityType.ClrType.Should().Be(typeof(SidebarHideRule));
        fk.Properties.Single().Name.Should().Be("RuleId");
        fk.DeleteBehavior.Should().Be(DeleteBehavior.Cascade);
        Item.FindProperty("NavKey")!.GetMaxLength().Should().Be(128);
        Item.FindProperty("NavKey")!.IsNullable.Should().BeFalse();
    }

    [Fact]
    public void TheItem_IsUniquePerRuleAndKey()
    {
        var unique = Item.GetIndexes().Where(i => i.IsUnique).ToList();
        unique.Should().ContainSingle().Which.Properties.Select(p => p.Name).Should().Equal("RuleId", "NavKey");
    }

    [Fact]
    public async Task TwoItemsWithTheSameKeyInOneRule_AreRejected_TheSameKeyInTwoRulesIsFine()
    {
        var a = await _w.AddRuleAsync("a", null, null, null, null, "Nav2_People");
        await _w.AddRuleAsync("b", null, null, null, null, "Nav2_People");

        _w.Db.SidebarHideRuleItems.Add(new SidebarHideRuleItem { RuleId = a.Id, NavKey = "Nav2_People" });
        var act = () => _w.Db.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task DeletingARule_DeletesItsItems_AndOnlyItsItems()
    {
        var doomed = await _w.AddRuleAsync("doomed", null, null, null, null, "Nav2_People", "Requests");
        var kept = await _w.AddRuleAsync("kept", 100, null, null, null, "Nav2_People");

        await _w.Db.SidebarHideRules.Where(r => r.Id == doomed.Id).ExecuteDeleteAsync();

        (await _w.Db.SidebarHideRuleItems.Select(i => i.RuleId).ToListAsync()).Should().Equal(kept.Id);
    }

    [Fact]
    public async Task ARuleSurvives_WhenAFilterTargetRowIsDeleted_AndItsFilterIdIsLeftAlone()
    {
        // Foreign keys are ON in this world. Deleting the desk a rule names must not delete, null or block the rule.
        var rule = await _w.AddRuleAsync("desk 3 rule", null, null, null, W.DeskDror, "Nav2_People");

        await _w.Db.Companies.Where(c => c.Id == W.DeskDror).ExecuteDeleteAsync();

        var after = await _w.Db.SidebarHideRules.AsNoTracking().SingleAsync(r => r.Id == rule.Id);
        after.DeskCompanyId.Should().Be(W.DeskDror, "no foreign key: the stale id stays and matches nobody");
    }
}
