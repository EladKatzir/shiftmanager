using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-24 review I-1 (tenant isolation): a description can carry text a user typed ("Created chore 'user 400'"), so the ids the
/// display-time resolver finds in a row are NOT ids the viewer may already see. On the desk audit page (<c>crossDesk: false</c>) the
/// names are read THROUGH the tenant filter: only the viewed desk's people and shifts are named, and a reference the filter hides
/// stays exactly as stored - never "(deleted)", because the page must not reveal whether the id exists on another desk. The Owner's
/// cross-desk search (<c>crossDesk: true</c>) keeps naming any desk's people.
/// </summary>
public sealed class AuditReferenceResolverScopeTests : IAsyncLifetime
{
    private AuditPagesWorld _w = null!;

    public async Task InitializeAsync()
    {
        _w = await AuditPagesWorld.CreateAsync();
        var db = _w.Db;
        db.Users.AddRange(
            new AppUser { Id = 1, Email = "one@test", DisplayName = "Uno Person", CompanyId = 1, IsActive = true },
            new AppUser { Id = 12, Email = "twelve@test", DisplayName = "Twelve Person", CompanyId = 2, IsActive = true });
        db.ShiftTypes.Add(new ShiftType { Id = 6, Key = ShiftType.KEY_MORNING, Start = new TimeOnly(6, 0), End = new TimeOnly(14, 0), MoleculeId = 1, CompanyId = 2 });
        db.ShiftInstances.AddRange(
            new ShiftInstance { Id = 127, CompanyId = 1, ShiftTypeId = 5, WorkDate = new DateOnly(2026, 12, 16), Name = "", StaffingRequired = 1 },
            new ShiftInstance { Id = 300, CompanyId = 2, ShiftTypeId = 6, WorkDate = new DateOnly(2026, 12, 17), Name = "Other Desk Shift", StaffingRequired = 1 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync() => await _w.DisposeAsync();

    private async Task<string> RenderAsync(bool crossDesk, string description)
        => (await new AuditReferenceResolver(_w.Db).RenderAsync(new List<AuditLog> { new() { Id = 1, Description = description } }, crossDesk)).Single();

    [Fact]
    public async Task DeskScope_NamesOnlyThePeopleAndShiftsOfTheViewedDesk()
    {
        var text = await RenderAsync(crossDesk: false, "Assigned user 12 and user 1 to shift instance 300 and shift instance 127");

        text.Should().Be("Assigned user 12 and Uno Person (1) to shift instance 300 and Night Shift 2026-12-16 (127)",
            "desk 2's person and shift are not the viewer's to see: they stay as stored; desk 1's are named");
    }

    [Fact]
    public async Task DeskScope_AnIdItCannotSee_NeverBecomesDeleted_SoTheIdsExistenceIsNotRevealed()
    {
        var text = await RenderAsync(crossDesk: false, "user 999 and trainee 12 and shift instance 888 and shift type 777");

        text.Should().Be("user 999 and trainee 12 and shift instance 888 and shift type 777",
            "a missing id and an id of another desk look the same on the desk page");
    }

    [Fact]
    public async Task DeskScope_AShiftTypeIsNamedOnlyWhenTheViewedDeskHasShiftsOfIt()
    {
        var text = await RenderAsync(crossDesk: false, "type 5 and shift type 5 and shift type 6");

        text.Should().Be("type 5 and Night Shift (5) and shift type 6",
            "type 5 has desk 1 shifts; type 6 is used only by desk 2's shift");
    }

    [Fact]
    public async Task DeskScope_ATypedRunOfIds_RevealsNothingOfOtherDesks()
    {
        var typed = "Created chore '" + string.Join(" ", Enumerable.Range(1, 30).Select(i => $"user {i}")) + " shift instance 300 shift type 6'";

        var text = await RenderAsync(crossDesk: false, typed);

        text.Should().NotContain("Twelve Person").And.NotContain("Other Desk Shift").And.NotContain("(deleted)");
        text.Should().Contain("Uno Person (1)", "the viewed desk's own person is still named");
    }

    [Fact]
    public async Task DeskScope_StillCostsOneQueryPerKind()
    {
        var page = new List<AuditLog> { new() { Id = 1, Description = "user 1 user 12 shift instance 127 shift instance 300 shift type 5 shift type 6" } };
        _w.Counter.Reset();

        await new AuditReferenceResolver(_w.Db).RenderAsync(page, crossDesk: false);

        _w.Counter.Commands.Should().HaveCount(3, "one batched read for the people, one for the shift types, one for the shift instances");
    }

    [Fact]
    public async Task OwnerScope_StillNamesAnyDesksPeopleAndShifts()
    {
        var text = await RenderAsync(crossDesk: true, "Assigned user 12 to shift instance 300 of shift type 6 and user 999");

        text.Should().Be("Assigned Twelve Person (12) to Other Desk Shift 2026-12-17 (300) of Morning Shift (6) and #999 (deleted)");
    }
}
