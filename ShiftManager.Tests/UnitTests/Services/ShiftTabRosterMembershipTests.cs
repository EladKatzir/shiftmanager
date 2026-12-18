using System.Globalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Plan 11, C2 (tab gap 5): the By Person roster of a tab and the tab picker must agree for a person who sits on more than
/// one desk. The picker (<c>ShiftTabService.GetInTabUserIdsAsync</c>) counts a person when their home desk OR a live
/// (non-deleted) <c>CompanyMembership</c> is one of the tab's desks; the roster used the home desk only, so a person
/// assignable on a tab never appeared in its By Person rows. The roster now uses the picker's rule
/// (<see cref="ShiftCalendarQueries.IsOnTabRoster(IReadOnlySet{int}, int, IReadOnlySet{int}, bool)"/>), on the page and in the
/// annotation anchor validator.
///
/// <para>World: <see cref="W"/> (real SQLite). Tab Geo = M1/Alhut, desks {Desk1}, shift types {AlhutMorning}. Eve is Desk2's
/// (Alhut, assignment 40 days away, so no cross-over row in the 7-day window) and is NOT on Geo's roster until she is a member
/// of Desk1. The page is the real <c>BuildUserBasedCalendarAsync</c>; the validator is the real one over a context that
/// belongs to another desk (Desk7).</para>
/// </summary>
public sealed class ShiftTabRosterMembershipTests : IDisposable
{
    private readonly W _world = W.Create();

    public void Dispose() => _world.Dispose();

    private void AddMembership(int userId, int deskId, bool deleted = false)
    {
        _world.Db.CompanyMemberships.Add(new CompanyMembership
        {
            UserId = userId,
            CompanyId = deskId,
            IsPrimary = false,
            IsDeleted = deleted,
            DeletedAt = deleted ? DateTime.UtcNow : null,
            GrantedBy = W.Owner
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private void Change(int userId, Action<AppUser> edit)
    {
        var user = _world.Db.Users.IgnoreQueryFilters().Single(u => u.Id == userId);
        edit(user);
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    /// <summary>The people the real Shifts page draws as By Person rows on the Alhut calendar of Molecule 1 (null = All).</summary>
    private async Task<HashSet<int>> RosterAsync(int? tab)
    {
        using var page = new ShiftsPageKit(_world, W.POwner);
        var model = page.Model(W.Molecule1, W.Alhut, tab, "user");
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);
        return model.CalendarData.Rows
            .Select(r => int.Parse(r.Id.AsSpan("user-".Length), NumberStyles.None, CultureInfo.InvariantCulture))
            .ToHashSet();
    }

    private async Task<AnchorValidationResult> ValidateAsync(int tab, int userId)
    {
        using var db = _world.ContextFor(W.Desk7);
        return await W.Validator(db).ValidateAsync(new CellAnchor(
            CalendarRef.Shifts(W.Molecule1, W.Alhut, tab), AnnotationAnchorKind.PersonDay, W.D, userId));
    }

    // ---- the page and the validator follow the picker -------------------------------------------------------------

    [Fact]
    public async Task APersonWithAMembershipOfTheTabsDesk_IsOnTheTabsRoster()
    {
        (await RosterAsync(W.TabGeo)).Should().NotContain(W.Eve, "Desk2 is not one of Geo's desks and she has no cross-over row");

        AddMembership(W.Eve, W.Desk1);

        var roster = await RosterAsync(W.TabGeo);
        roster.Should().Contain(W.Eve, "her live membership of Desk1 puts her on Geo, as the tab picker does");
        roster.Should().Contain(W.Alice, "a home-desk person stays");
        roster.Should().NotContain(W.Frank, "another Desk2 person without a membership stays off");
    }

    [Fact]
    public async Task TheAnchorValidator_AcceptsAPersonWithAMembershipOfTheTabsDesk()
    {
        (await ValidateAsync(W.TabGeo, W.Eve)).Ok.Should().BeFalse("before the membership she is off Geo's roster");

        AddMembership(W.Eve, W.Desk1);

        var result = await ValidateAsync(W.TabGeo, W.Eve);
        result.Ok.Should().BeTrue("the validator uses the roster rule of the page (rejected: {0})", result.Reason);
        result.SubjectFacts.Should().Be(new SubjectFacts(W.Eve, W.Desk2, true));
    }

    [Fact]
    public async Task ADeletedMembership_KeepsThePersonOffTheTabsRoster()
    {
        AddMembership(W.Eve, W.Desk1, deleted: true);

        (await RosterAsync(W.TabGeo)).Should().NotContain(W.Eve);
    }

    [Fact]
    public async Task ADeletedMembership_IsRefusedByTheAnchorValidator()
    {
        AddMembership(W.Eve, W.Desk1, deleted: true);

        var result = await ValidateAsync(W.TabGeo, W.Eve);

        result.Ok.Should().BeFalse();
        result.Error.Should().Be(AnchorValidationError.Invalid);
        result.Reason.Should().Be(AnchorRejection.SubjectNotInRoster);
        result.SubjectFacts.Should().Be(new SubjectFacts(W.Eve, W.Desk2, false));
    }

    [Fact]
    public async Task ATabWithoutDesks_KeepsEveryoneOnTheRoster()
    {
        AddMembership(W.Eve, W.Desk1);
        AddMembership(W.Frank, W.Desk1, deleted: true);

        var all = await RosterAsync(null);
        var tacti = await RosterAsync(W.TabTacti);

        all.Should().NotBeEmpty();
        tacti.Should().BeEquivalentTo(all, "Tacti names no desk: no restriction, whatever the memberships say");
        tacti.Should().Contain(EveAndFrank);
    }

    private static readonly int[] EveAndFrank = { W.Eve, W.Frank };

    // ---- the rule ---------------------------------------------------------------------------------------------------

    private static readonly int[] NoDesks = Array.Empty<int>();
    private static readonly int[] Desks1And2 = { 1, 2 };
    private static readonly int[] Desk2Only = { 2 };
    private static readonly int[] Desk3Only = { 3 };

    /// <summary>Tab desks, home desk, member desks, has a cross-over row, expected.</summary>
    public static TheoryData<int[], int, int[], bool, bool> TruthTable => new()
    {
        { NoDesks, 1, NoDesks, false, true },        // the tab names no desk: the whole roster
        { Desks1And2, 1, NoDesks, false, true },     // the home desk is one of the tab's desks
        { Desk2Only, 1, Desk2Only, false, true },    // a live membership of one of the tab's desks
        { Desk2Only, 1, NoDesks, true, true },       // a cross-over row on the tab
        { Desk2Only, 1, Desk3Only, false, false },   // a membership of a desk the tab does not name, and nothing else
    };

    [Theory]
    [MemberData(nameof(TruthTable))]
    public void TheOverload_IsTheUnionOfFourReasons(int[] tabDesks, int homeDesk, int[] memberDesks, bool crossOver, bool expected)
    {
        ShiftCalendarQueries.IsOnTabRoster(tabDesks.ToHashSet(), homeDesk, memberDesks.ToHashSet(), crossOver)
            .Should().Be(expected);
    }

    // ---- cost: plan 11 section 7 (C2) -----------------------------------------------------------------------------

    /// <summary>How many CompanyMemberships commands one By Person render of the page sends (whatever else reads them).</summary>
    private async Task<int> PageMembershipReadsAsync(int? tab)
    {
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(_world, W.POwner, interceptor: counter);
        var model = page.Model(W.Molecule1, W.Alhut, tab, "user");
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);
        return counter.CountFor("CompanyMemberships");
    }

    /// <summary>The membership reads and the cross-over (assignment) reads of one PersonDay validation.</summary>
    private async Task<(int Memberships, int CrossOverRows)> ValidatorReadsAsync(int? tab, int userId)
    {
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(_world, W.POwner, interceptor: counter);
        counter.Reset();
        await W.Validator(page.Db).ValidateAsync(new CellAnchor(
            CalendarRef.Shifts(W.Molecule1, W.Alhut, tab), AnnotationAnchorKind.PersonDay, W.D, userId));
        return (counter.CountFor("CompanyMemberships"), counter.CountFor("ShiftAssignments"));
    }

    [Fact]
    public async Task TheMembershipRead_IsOneQueryPerRoster_AndOnlyWhenTheAnswerNeedsIt()
    {
        // The page: a tab naming desks adds ONE membership read to the render (whatever the roster size); a tab naming no
        // desk adds none. Differences, so a read some other part of the render makes is not counted as C2's.
        var pageWithoutTab = await PageMembershipReadsAsync(null);
        (await PageMembershipReadsAsync(W.TabGeo)).Should().Be(pageWithoutTab + 1, "one read for the whole roster");
        (await PageMembershipReadsAsync(W.TabTacti)).Should().Be(pageWithoutTab, "a tab that names no desk keeps everyone: nothing to read");

        // The validator reads only what the answer needs: the tab's desks first; the home desk or an empty tab ends it;
        // then the memberships; the cross-over rows only when the answer is still no.
        AddMembership(W.Eve, W.Desk1);
        async Task<(int Memberships, int CrossOverRows)> ExtraAsync(int? tab, int userId)
        {
            var without = await ValidatorReadsAsync(null, userId);
            var with = await ValidatorReadsAsync(tab, userId);
            return (with.Memberships - without.Memberships, with.CrossOverRows - without.CrossOverRows);
        }

        (await ExtraAsync(W.TabGeo, W.Alice)).Should().Be((0, 0), "her home desk is Geo's: nothing else is read");
        (await ExtraAsync(W.TabTacti, W.Eve)).Should().Be((0, 0), "Tacti names no desk: nothing else is read");
        (await ExtraAsync(W.TabGeo, W.Eve)).Should().Be((1, 0), "her membership answers: the cross-over rows are not read");
        (await ExtraAsync(W.TabGeo, W.Frank)).Should().Be((1, 1), "no home desk, no membership: the cross-over rows decide");
    }

    // ---- security: only people already on the roster, only active and not group accounts -----------------------------

    [Fact]
    public async Task AnInactivePerson_WithALiveMembership_StaysOffTheRosterAndIsRefused()
    {
        AddMembership(W.Frank, W.Desk1);
        (await RosterAsync(W.TabGeo)).Should().Contain(W.Frank, "control: while active, the membership puts him on Geo");

        Change(W.Frank, u => u.IsActive = false);

        (await RosterAsync(W.TabGeo)).Should().NotContain(W.Frank);
        var result = await ValidateAsync(W.TabGeo, W.Frank);
        result.Ok.Should().BeFalse();
        result.Reason.Should().Be(AnchorRejection.SubjectNotInRoster);
    }

    [Fact]
    public async Task AGroupAccount_WithALiveMembership_StaysOffTheRosterAndIsRefused()
    {
        AddMembership(W.Gil, W.Desk1);
        (await RosterAsync(W.TabGeo)).Should().Contain(W.Gil, "control: as a standard account, the membership puts him on Geo");

        Change(W.Gil, u => u.AccountType = AccountType.GroupUser);

        (await RosterAsync(W.TabGeo)).Should().NotContain(W.Gil);
        var result = await ValidateAsync(W.TabGeo, W.Gil);
        result.Ok.Should().BeFalse();
        result.Reason.Should().Be(AnchorRejection.SubjectNotInRoster);
    }

    // ---- security: nobody outside the tab's desks or the molecule roster appears -------------------------------------

    [Fact]
    public async Task AMembership_NeverWidensBeyondTheTabsDesksOrTheMoleculeRoster()
    {
        // Dan's home desk (Desk3) is Molecule 2's: he is not on Molecule 1's By Person roster at all, so a membership of
        // Geo's Desk1 must not pull him in. Eve's live membership is of Desk3, a desk Geo does not name.
        AddMembership(W.Dan, W.Desk1);
        AddMembership(W.Eve, W.Desk3);

        var roster = await RosterAsync(W.TabGeo);
        roster.Should().NotContain(W.Dan);
        roster.Should().NotContain(W.Eve);
        (await ValidateAsync(W.TabGeo, W.Dan)).Reason.Should().Be(AnchorRejection.SubjectNotInRoster);
        (await ValidateAsync(W.TabGeo, W.Eve)).Reason.Should().Be(AnchorRejection.SubjectNotInRoster);
    }
}
