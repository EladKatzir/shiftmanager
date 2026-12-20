using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.RoleGuardWorld;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// M1: the user-edit handlers (job type, account type, shift/chore participation, gender) checked only "may you edit users in that
/// company". Toggle, role change, reset password, unlock and delete also check rank (never act on someone more senior); these did
/// not, so a Lead who can now see the whole molecule could switch a MoleculeAdmin to a group account, which silently cancels their
/// future shifts, chores and on-call.
///
/// Same rank and below stays allowed (the rule every other handler on the page uses), and an administrator is exempt - so the
/// guard removes acting UPWARD, nothing else. M2 (a peer of the same rank in another desk) is pinned as allowed: it is the owner's
/// call and today's behaviour of every other handler.
/// </summary>
public sealed class SeniorUserEditGuardTests : IAsyncLifetime
{
    private W _w = null!;
    private int _owner, _molAdmin, _brDirector, _lead, _leadPeer, _employee;

    public async Task InitializeAsync()
    {
        _w = await W.CreateAsync();
        _owner = await _w.UserAsync("owner@t", "Owner", W.C2);
        _molAdmin = await _w.UserAsync("moladmin@t", "MoleculeAdmin", W.C2);
        _brDirector = await _w.UserAsync("brd@t", "BRDirector", W.C2);
        _lead = await _w.UserAsync("lead@t", "Lead", W.C1);
        _leadPeer = await _w.UserAsync("leadpeer@t", "Lead", W.C2);   // another desk of the same molecule, same rank
        _employee = await _w.UserAsync("emp@t", "Employee", W.C2);
    }

    public Task DisposeAsync() { _w.Dispose(); return Task.CompletedTask; }

    private async Task<(int? JobType, AccountType Account, bool Shifts, bool Chores, Gender Gender)> StateAsync(int id)
    {
        var u = await _w.Db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id);
        return (u.JobTypeId, u.AccountType, u.DoesShifts, u.DoesChores, u.Gender);
    }

    /// <summary>Every guarded handler, each trying to change the value away from what it is now.</summary>
    private async Task EditEverythingAsync(int actor, int target)
    {
        var page = () => _w.UsersPage(actor);
        await page().OnPostJobTypeAsync(target, null);
        await page().OnPostAccountTypeAsync(target, (int)AccountType.GroupUser);
        await page().OnPostDoesShiftsAsync(target, false);
        await page().OnPostDoesChoresAsync(target, false);
        await page().OnPostGenderAsync(target, (int)Gender.Female);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("molAdmin")]
    [InlineData("brDirector")]
    public async Task Lead_CannotEditAMoreSeniorUser_AnyOfTheFiveHandlers(string who)
    {
        var target = who switch { "owner" => _owner, "molAdmin" => _molAdmin, _ => _brDirector };
        var before = await StateAsync(target);

        await EditEverythingAsync(_lead, target);

        (await StateAsync(target)).Should().Be(before, "a Lead may not change a more senior user's job type, account type, participation or gender");
    }

    [Fact]
    public async Task Lead_StillEditsAnEmployeeOfAnotherDeskInTheirMolecule()
    {
        await EditEverythingAsync(_lead, _employee);

        var after = await StateAsync(_employee);
        after.JobType.Should().BeNull();
        after.Account.Should().Be(AccountType.GroupUser);
        after.Shifts.Should().BeFalse();
        after.Chores.Should().BeFalse();
        after.Gender.Should().Be(Gender.Female);
    }

    [Fact]
    public async Task Lead_StillEditsAPeerOfTheSameRank_InAnotherDesk_OwnerDecisionM2()
    {
        // Same rank is allowed by the rule every other handler uses (reset password, deactivate, delete). Whether peers across desks of a
        // molecule should be off limits is the owner's decision; this pins today's behaviour so it only changes on purpose.
        await EditEverythingAsync(_lead, _leadPeer);

        var after = await StateAsync(_leadPeer);
        after.Shifts.Should().BeFalse();
        after.Gender.Should().Be(Gender.Female);
    }

    [Fact]
    public async Task ASeniorUser_StillEditsTheirOwnRow_AndAnAdministratorStillEditsAnyone()
    {
        await _w.UsersPage(_brDirector).OnPostGenderAsync(_brDirector, (int)Gender.Male);
        (await StateAsync(_brDirector)).Gender.Should().Be(Gender.Male, "editing yourself is never an 'act upward'");

        await EditEverythingAsync(_owner, _brDirector);
        var after = await StateAsync(_brDirector);
        after.Shifts.Should().BeFalse("the Owner holds AdminAccess, which is exempt");
        after.Account.Should().Be(AccountType.GroupUser);
    }

    [Fact]
    public async Task ABRDirector_StillEditsALead_BelowThem()
    {
        await _w.UsersPage(_brDirector).OnPostDoesShiftsAsync(_leadPeer, false);

        (await StateAsync(_leadPeer)).Shifts.Should().BeFalse();
    }
}
