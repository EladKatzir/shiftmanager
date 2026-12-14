using System.Globalization;
using System.Text;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// ANN-PERF (R162): <see cref="CalendarAnnotationAuthorizer.GetPermissionsAsync"/> reads the caller's grant rows ONCE per
/// evaluation instead of once per grant key. That is a query-shape change only, so every answer must be what it was. This
/// class pins every field of the permission object for every persona and actor of <see cref="CalendarAnnotationWorld"/> on
/// every kind of calendar level (On-Duty areas, Chores molecules, Shifts board / job type / tab / inactive tab / Tech,
/// Overview active desk and Team projections, other Project), plus grant shapes the role templates do not produce (desk rows
/// with and without a job type, Project rows, Area rows, self-scoped rows, non-CanOwn rows). The canonical dump was hashed
/// at 895e403 + 32f8c60 (the authorizer as it was, one grant read per key) BEFORE the change; the hash must not move.
/// Review M4 (reproduced in a scratch worktree at 32f8c60 with this file copied in): the matrix without the inactive grant type
/// hashed 07ec5c9c...118857 there and here; with it (this file), 7b2a512d...441621 there and here.
/// On a mismatch the full dump is in the failure message.
/// </summary>
public sealed class AnnotationPermissionsGoldenTests : IDisposable
{
    private const string GoldenSha256 = "7b2a512d0572fc864d42075f3818f0ee9ef33c0e34ac99ab5031f15c34441621";

    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    private static readonly int[] Actors =
    {
        W.Owner, W.Employee, W.Lead, W.MultiDesk, W.AreaViewer, W.OnCallEditor, W.AreaChoreViewer, W.ChoreAssigner, W.P2User,
        W.M2ShiftViewer
    };

    private static CalendarRef[] Calendars() => new[]
    {
        CalendarRef.OnDuty(W.Area1), CalendarRef.OnDuty(W.Area2), CalendarRef.OnDuty(W.Area3),
        CalendarRef.Chores(W.Molecule1), CalendarRef.Chores(W.Molecule2), CalendarRef.Chores(W.Molecule4),
        CalendarRef.Chores(W.Molecule6Tech),
        CalendarRef.Shifts(W.Molecule1, null), CalendarRef.Shifts(W.Molecule1, W.Alhut), CalendarRef.Shifts(W.Molecule1, W.Text),
        CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo), CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabOldInactive),
        CalendarRef.Shifts(W.Molecule2, W.Alhut), CalendarRef.Shifts(W.Molecule6Tech, null),
        CalendarRef.Shifts(W.Molecule4, W.P2Job),
        CalendarRef.Overview(W.Desk1), CalendarRef.Overview(W.Desk2), CalendarRef.Overview(W.Desk3),
        CalendarRef.Overview(W.Desk4), CalendarRef.Overview(W.Desk7)
    };

    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        // Grant shapes the templates do not produce, spread over personas so that Covers / HoldsInProject see each of them.
        _world.Grant(W.PEmployee, "AssignChores", companyId: W.Desk1);
        _world.Grant(W.PEmployee, "ManageOnDuty", companyId: W.Desk2);
        _world.Grant(W.PEmployee, "WriteOverviewNotes", companyId: W.Desk2);
        _world.Grant(W.PTrainee, "AssignKatzinDuties", areaId: W.Area1);
        _world.Grant(W.PTrainee, "WriteOverviewNotes", moleculeId: W.Molecule1);
        _world.Grant(W.PLead, "ManageOnDuty", areaId: W.Area1);
        _world.Grant(W.PLead, "AdminAccess", moleculeId: W.Molecule2);
        _world.Grant(W.PAssigner, "AssignShifts", projectId: W.Project2);
        _world.Grant(W.PAssigner, "EditOnCallCalendar");
        _world.Grant(W.PTemplateless, "AssignHakamDuties", areaId: W.Area3);
        _world.Grant(W.PTemplateless, "WriteOverviewNotes", projectId: W.Project1);
        var types = ShiftManager.Data.SeedData.GrantTypeSeed.GetGrantTypes();
        int TypeId(string key) => types.Single(g => g.Key == key).Id;
        _world.Db.Grants.Add(new Grant { UserId = W.PMil, GrantTypeId = TypeId("AssignShifts"), MoleculeId = W.Molecule1, JobTypeId = W.Text, CanOwn = true });
        _world.Db.Grants.Add(new Grant { UserId = W.PGroupUser, GrantTypeId = TypeId("ManageOnDuty"), CompanyId = W.Desk1, JobTypeId = W.Alhut, CanOwn = true });
        _world.Db.Grants.Add(new Grant { UserId = W.PGroupUser, GrantTypeId = TypeId("AssignChores"), MoleculeId = W.Molecule1, CanOwn = false });
        _world.Db.Grants.Add(new Grant { UserId = W.PGroupUser, GrantTypeId = TypeId("WriteOverviewNotes"), JobTypeId = W.Alhut, CanOwn = true });
        // Review M4: one grant type the authorizer asks for is inactive (its rows stay), so the "no active grant type" branch
        // of the grant read is in the matrix too (AssignKatzinDuties: an on-call key, and a seeded row of PTrainee above).
        _world.Db.GrantTypes.Single(g => g.Key == "AssignKatzinDuties").IsActive = false;
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    private static string Flag(bool value) => value ? "1" : "0";

    private static string Line(int persona, CalendarRef calendar, CalendarContext context, CalendarAnnotationPermissions p) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{persona}|{calendar.ScopeKey}|ctx:{Flag(context.CanView)},{context.ProjectId},{context.ReadOnlyReason}" +
            $"|perm:{p.UserId},{Flag(p.CanView)},{p.Calendar?.ScopeKey},{p.ProjectId},{p.AreaId},{p.ReadOnlyReason}," +
            $"N{Flag(p.HasNotePermission)},A{Flag(p.IsCalendarAssigner)},M{Flag(p.IsCalendarModerator)}," +
            $"D{Flag(p.CanWriteDeskFreeText)},T{Flag(p.IsTrainee)},S[{string.Join(',', p.AssignableShiftTypeIds.Order())}]");

    [Fact]
    public async Task EveryPermissionOfEveryPersonaOnEveryCalendarLevel_IsWhatItWasBeforeTheBatchedGrantRead()
    {
        await SeedAsync();
        var dump = new StringBuilder();
        foreach (var persona in W.PersonaIds.Concat(Actors))
        {
            // Each persona on its home desk, and the Owner also switched to Desk 4 (Project 2) and a member switched to Desk 7.
            var desks = persona == W.Owner ? new int?[] { null, W.Desk4 }
                : persona == W.MultiDesk ? new int?[] { null, W.Desk7 }
                : new int?[] { null };
            foreach (var desk in desks)
            {
                using var caller = _world.As(persona, desk);
                var resolver = W.Resolver(caller);
                var authorizer = W.Authorizer(caller);
                foreach (var calendar in Calendars())
                {
                    var context = await resolver.ResolveAsync(calendar.ScopeKey, persona);
                    // Not-viewable contexts are evaluated as well: GetPermissionsAsync must answer None for them.
                    var permissions = await authorizer.GetPermissionsAsync(context, persona);
                    dump.Append(desk?.ToString(CultureInfo.InvariantCulture) ?? "-").Append('|')
                        .Append(Line(persona, calendar, context, permissions)).Append('\n');
                }
            }
        }

        var text = dump.ToString();
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        sha.Should().Be(GoldenSha256, $"every permission must be what the per-key grant read answered (actual {sha}). Dump:\n" + text);
    }
}
