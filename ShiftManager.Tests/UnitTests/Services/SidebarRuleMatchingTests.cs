using FluentAssertions;
using ShiftManager.Models.Navigation;
using ShiftManager.Services.Navigation;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-19 (R167 + Q4 = A): which people a rule covers. A person is the tuple (role template, job type, home molecule, home
/// desk); a rule has the same four filters and a NULL filter means "all". A rule matches when EVERY non-null filter equals the
/// person's value; a person who has no value (null) never equals a non-null filter. Pure - the database half (the same rule
/// evaluated in SQL, the home-desk-not-viewed-desk guarantee, the dangling filter ids) is in <see cref="SidebarRuleServiceTests"/>.
/// </summary>
public class SidebarRuleMatchingTests
{
    private static readonly SidebarTuple Soldier = new(RoleTemplateId: 100, JobTypeId: 7, MoleculeId: 10, DeskCompanyId: 1);

    private static SidebarHideRule Rule(int? role = null, int? job = null, int? molecule = null, int? desk = null) =>
        new() { RoleTemplateId = role, JobTypeId = job, MoleculeId = molecule, DeskCompanyId = desk };

    [Fact]
    public void ARuleWithNoFilters_MatchesEveryone_EvenAPersonWithNoValues()
    {
        SidebarRuleMatcher.Matches(Rule(), Soldier).Should().BeTrue();
        SidebarRuleMatcher.Matches(Rule(), new SidebarTuple(null, null, null, null)).Should().BeTrue();
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void TheRoleTemplateFilter_MatchesOnlyThatTemplate(int ruleRole, bool expected)
    {
        SidebarRuleMatcher.Matches(Rule(role: ruleRole), Soldier).Should().Be(expected);
    }

    [Fact]
    public void ATemplateRule_NeverMatchesAPersonWithoutATemplate()
    {
        SidebarRuleMatcher.Matches(Rule(role: 100), Soldier with { RoleTemplateId = null }).Should().BeFalse();
    }

    [Fact]
    public void AJobTypeRule_NeverMatchesAPersonWithoutAJobType()
    {
        SidebarRuleMatcher.Matches(Rule(job: 7), Soldier with { JobTypeId = null }).Should().BeFalse();
        SidebarRuleMatcher.Matches(Rule(job: 7), Soldier).Should().BeTrue();
        SidebarRuleMatcher.Matches(Rule(job: 8), Soldier).Should().BeFalse();
    }

    [Fact]
    public void AMoleculeRule_NeverMatchesAPersonWhoseDeskHasNoMolecule()
    {
        SidebarRuleMatcher.Matches(Rule(molecule: 10), Soldier with { MoleculeId = null }).Should().BeFalse();
        SidebarRuleMatcher.Matches(Rule(molecule: 10), Soldier).Should().BeTrue();
        SidebarRuleMatcher.Matches(Rule(molecule: 20), Soldier).Should().BeFalse();
    }

    [Fact]
    public void ADeskRule_MatchesTheHomeDeskOfTheTuple()
    {
        SidebarRuleMatcher.Matches(Rule(desk: 1), Soldier).Should().BeTrue();
        SidebarRuleMatcher.Matches(Rule(desk: 2), Soldier).Should().BeFalse();
    }

    [Fact]
    public void EveryNonNullFilterMustMatch_TheFiltersAreAnd_NotOr()
    {
        // "Oren Alhut / Employee": the example of the owner's request.
        SidebarRuleMatcher.Matches(Rule(role: 100, job: 7, molecule: 10, desk: 1), Soldier).Should().BeTrue();
        SidebarRuleMatcher.Matches(Rule(role: 100, job: 7, molecule: 10, desk: 2), Soldier).Should().BeFalse("one wrong filter is enough");
        SidebarRuleMatcher.Matches(Rule(role: 101, job: 7, molecule: 10, desk: 1), Soldier).Should().BeFalse();
        SidebarRuleMatcher.Matches(Rule(role: 100, job: 8, molecule: 10, desk: 1), Soldier).Should().BeFalse();
        SidebarRuleMatcher.Matches(Rule(role: 100, job: 7, molecule: 20, desk: 1), Soldier).Should().BeFalse();
    }

    [Fact]
    public void ARuleWhoseFilterTargetNoLongerExists_MatchesNobody()
    {
        // No foreign keys on the filter columns (PT-19): a deleted role template/job type/molecule/desk leaves its id behind in
        // the rule. A real person never carries that id, so the rule stops matching - it never widens to "all".
        SidebarRuleMatcher.Matches(Rule(role: 99999), Soldier).Should().BeFalse();
        SidebarRuleMatcher.Matches(Rule(job: 99999), Soldier).Should().BeFalse();
        SidebarRuleMatcher.Matches(Rule(molecule: 99999), Soldier).Should().BeFalse();
        SidebarRuleMatcher.Matches(Rule(desk: 99999), Soldier).Should().BeFalse();
    }
}
