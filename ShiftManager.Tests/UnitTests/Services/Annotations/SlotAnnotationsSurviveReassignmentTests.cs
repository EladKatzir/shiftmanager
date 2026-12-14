using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Support;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// QA-02b1 gap X2 (NT-17): the annotations of a SHIFT SLOT (the cell of a shift type on a date: its Free Text and its
/// Cell Notes) belong to the slot, not to whoever is assigned to it. Reassigning the slot — the assignee leaves, another
/// person takes the place, or the day's instance disappears and comes back — leaves the text, the notes and their
/// revision history exactly as they were.
///
/// <para>Data layer, real SQLite with foreign keys enforced: the annotation rows are keyed by (scope key, ShiftSlot, date,
/// shift type id) and hold no key to a shift instance or an assignment, so removing or replacing those rows cannot reach
/// them. The test pins both halves: the schema has no such key, and the rows read back unchanged after the reassignment.</para>
/// </summary>
public sealed class SlotAnnotationsSurviveReassignmentTests : IAsyncLifetime
{
    private SqliteDbContextFixture _fx = null!;
    private readonly List<AppDbContext> _contexts = new();
    private readonly SettableClock _clock = new(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));

    private static readonly DateOnly D = new(2026, 12, 13);
    private const int Area = 1, Molecule = 1, Desk = 1, JobType = 1, ShiftTypeMorning = 1;
    private const int Writer = 10, Noter = 11, FirstAssignee = 12, SecondAssignee = 13;

    private static readonly CalendarRef All = CalendarRef.Shifts(Molecule, JobType);
    private static readonly CellAnchor Slot = new(All, AnnotationAnchorKind.ShiftSlot, D, ShiftTypeMorning);

    public async Task InitializeAsync()
    {
        _fx = await SqliteDbContextFixture.CreateAsync();
        var db = _fx.Db;
        db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        db.Areas.Add(new Area { Id = Area, ProjectId = 1, Name = "A1", DisplayName = "A1" });
        db.Molecules.Add(new Molecule { Id = Molecule, AreaId = Area, Name = "M1", DisplayName = "M1", Type = MoleculeType.Workforce });
        db.Companies.Add(new Company { Id = Desk, MoleculeId = Molecule, Name = "Desk1", Slug = "desk1", DisplayName = "Desk1" });
        db.JobTypes.Add(new JobType { Id = JobType, AreaId = Area, Name = "J1", DisplayName = "J1" });
        db.ShiftTypes.Add(new ShiftType { Id = ShiftTypeMorning, Key = "QA_X2_MORNING", Scope = ShiftScope.Molecule, MoleculeId = Molecule, JobTypeId = JobType });
        foreach (var id in new[] { Writer, Noter, FirstAssignee, SecondAssignee })
            db.Users.Add(new AppUser { Id = id, Email = $"user{id}@test.local", DisplayName = $"User {id}", CompanyId = Desk, IsActive = true });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        foreach (var ctx in _contexts)
            await ctx.DisposeAsync();
        await _fx.DisposeAsync();
    }

    private CalendarAnnotationService Svc()
    {
        var ctx = _fx.CreateContext();
        _contexts.Add(ctx);
        return new CalendarAnnotationService(ctx, _clock);
    }

    private async Task<int> AssignAsync(int userId)
    {
        await using var ctx = _fx.CreateContext();
        var instance = await ctx.ShiftInstances.IgnoreQueryFilters().FirstOrDefaultAsync(i => i.ShiftTypeId == ShiftTypeMorning && i.WorkDate == D);
        if (instance is null)
        {
            instance = new ShiftInstance { CompanyId = Desk, ShiftTypeId = ShiftTypeMorning, WorkDate = D, StaffingRequired = 1 };
            ctx.ShiftInstances.Add(instance);
            await ctx.SaveChangesAsync();
        }
        var assignment = new ShiftAssignment { CompanyId = Desk, ShiftInstanceId = instance.Id, UserId = userId };
        ctx.ShiftAssignments.Add(assignment);
        await ctx.SaveChangesAsync();
        return assignment.Id;
    }

    private async Task UnassignAsync(int assignmentId)
    {
        await using var ctx = _fx.CreateContext();
        await ctx.ShiftAssignments.IgnoreQueryFilters().Where(a => a.Id == assignmentId).ExecuteDeleteAsync();
    }

    private async Task<(CalendarFreeText Text, List<CalendarFreeTextRevision> Revisions, List<CalendarCellNote> Notes)> StoredAsync()
    {
        await using var ctx = _fx.CreateContext();
        var text = await ctx.CalendarFreeTexts.AsNoTracking().SingleAsync(t => t.AnchorKind == AnnotationAnchorKind.ShiftSlot && t.TargetId == ShiftTypeMorning);
        var revisions = await ctx.CalendarFreeTextRevisions.AsNoTracking().Where(r => r.FreeTextId == text.Id).OrderBy(r => r.Version).ToListAsync();
        var notes = await ctx.CalendarCellNotes.AsNoTracking().Where(n => n.AnchorKind == AnnotationAnchorKind.ShiftSlot && n.TargetId == ShiftTypeMorning).OrderBy(n => n.Id).ToListAsync();
        return (text, revisions, notes);
    }

    private async Task SeedSlotAnnotationsAsync()
    {
        (await Svc().SaveFreeTextAsync(Slot, "Bring the radio", 0, Writer)).Should().BeOfType<SaveResult.Saved>();
        _clock.Advance(TimeSpan.FromMinutes(5));
        (await Svc().SaveFreeTextAsync(Slot, "Bring the radio and the key", 1, Writer)).Should().BeOfType<SaveResult.Saved>();
        (await Svc().CreateNoteAsync(Slot, "Gate closes at 6", Noter)).Should().BeOfType<NoteResult.Saved>();
        (await Svc().CreateNoteAsync(Slot, "Ask for the supervisor", Writer)).Should().BeOfType<NoteResult.Saved>();
    }

    [Fact]
    public async Task TheAnnotationRows_HoldNoKeyToAShiftInstanceOrAnAssignment()
    {
        foreach (var type in new[] { typeof(CalendarFreeText), typeof(CalendarCellNote), typeof(CalendarFreeTextRevision), typeof(CalendarCellNoteRevision) })
        {
            var entity = _fx.Db.Model.FindEntityType(type)!;
            var principals = entity.GetForeignKeys().Select(fk => fk.PrincipalEntityType.ClrType).ToList();
            principals.Should().NotContain(new[] { typeof(ShiftInstance), typeof(ShiftAssignment) },
                "{0} is keyed by the slot (shift type + date), never by who is assigned", type.Name);
        }
    }

    [Fact]
    public async Task ReassigningTheSlot_LeavesItsFreeTextNotesAndHistoryUntouched()
    {
        await SeedSlotAnnotationsAsync();
        var first = await AssignAsync(FirstAssignee);
        var before = await StoredAsync();
        var detailBefore = await Svc().GetCellAsync(Slot);

        await UnassignAsync(first);
        await AssignAsync(SecondAssignee);

        var after = await StoredAsync();
        after.Text.Text.Should().Be(before.Text.Text);
        after.Text.Version.Should().Be(before.Text.Version);
        after.Text.UpdatedAt.Should().Be(before.Text.UpdatedAt);
        after.Text.UpdatedByUserId.Should().Be(before.Text.UpdatedByUserId);
        after.Revisions.Select(r => (r.Version, r.Text)).Should().Equal(before.Revisions.Select(r => (r.Version, r.Text)));
        after.Notes.Select(n => (n.Id, n.Text, n.Version, n.DeletedAt)).Should().Equal(before.Notes.Select(n => (n.Id, n.Text, n.Version, n.DeletedAt)));

        var detailAfter = await Svc().GetCellAsync(Slot);
        detailAfter.FreeText!.Text.Should().Be("Bring the radio and the key");
        detailAfter.FreeText.Version.Should().Be(2);
        detailAfter.Notes.Select(n => n.Text).Should().BeEquivalentTo(detailBefore.Notes.Select(n => n.Text));
        detailAfter.Notes.Should().HaveCount(2);
    }

    [Fact]
    public async Task ClearingTheSlotAndRemovingTheInstance_LeavesTheSlotAnnotationsInPlace()
    {
        await SeedSlotAnnotationsAsync();
        var assignment = await AssignAsync(FirstAssignee);
        var before = await StoredAsync();

        // The assignee goes and the day's instance is deleted (an empty slot has no instance row at all).
        await UnassignAsync(assignment);
        await using (var ctx = _fx.CreateContext())
            await ctx.ShiftInstances.IgnoreQueryFilters().Where(i => i.ShiftTypeId == ShiftTypeMorning && i.WorkDate == D).ExecuteDeleteAsync();

        var emptySlot = await StoredAsync();
        emptySlot.Text.Text.Should().Be(before.Text.Text, "the text outlives the instance");
        emptySlot.Notes.Should().HaveCount(2);
        (await Svc().GetCellAsync(Slot)).FreeText!.Text.Should().Be("Bring the radio and the key");

        // The slot is filled again later: the same annotations are there for the new assignee.
        await AssignAsync(SecondAssignee);
        var refilled = await StoredAsync();
        refilled.Text.Id.Should().Be(before.Text.Id);
        refilled.Text.Version.Should().Be(before.Text.Version);
        refilled.Notes.Select(n => n.Id).Should().Equal(before.Notes.Select(n => n.Id));
    }

    [Fact]
    public async Task EditingTheSlotText_AfterAReassignment_ContinuesTheSameVersionLine()
    {
        await SeedSlotAnnotationsAsync();
        var first = await AssignAsync(FirstAssignee);
        await UnassignAsync(first);
        await AssignAsync(SecondAssignee);

        var saved = await Svc().SaveFreeTextAsync(Slot, "New person, same slot", 2, SecondAssignee);

        saved.Should().BeOfType<SaveResult.Saved>().Which.Version.Should().Be(3, "the slot's own history continues");
        var stored = await StoredAsync();
        stored.Revisions.Select(r => r.Version).Should().Equal(1, 2, 3);
    }

    private sealed class SettableClock : TimeProvider
    {
        private DateTimeOffset _now;

        public SettableClock(DateTimeOffset now) => _now = now;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
