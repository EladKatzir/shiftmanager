using FluentAssertions;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Schedule;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12b (O4e): the personal timeline (the Home spine and /My) built its titles from English literals ("Shift — {title}",
/// "Training: ...", "8.0 hours", "On-Duty Hakam", "Chore: ...") and from the raw shift-type KEY. It now builds them from
/// resx strings and the resolved shift-type name, in the viewer's language and for the viewer's desk. Real SQLite, the real
/// resolver and the real resx strings (en and he-IL).
/// </summary>
public sealed class PersonalTimelineLocalizedTitlesTests : IDisposable
{
    private static readonly DateOnly From = PersonShiftWorld.Sunday;
    private static readonly DateOnly To = PersonShiftWorld.Sunday.AddDays(20);
    private readonly PersonShiftWorld _world = PersonShiftWorld.Create();

    public PersonalTimelineLocalizedTitlesTests()
    {
        var type = _world.Db.ShiftTypes.Find(PersonShiftWorld.Normal)!;
        type.NameEn = "manager morning";
        type.NameHe = "אחמש בוקר";
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    public void Dispose() => _world.Dispose();

    /// <summary>The kit names every instance "P009"; instances generated from a program have no name (their title comes from
    /// the shift type), so the instance is added with an empty name unless a test gives it one.</summary>
    private (int InstanceId, int[] SlotIds) AddUnnamed(int shiftTypeId, DateOnly date, int instanceDesk, params (int? UserId, int? SlotDesk)[] slots)
    {
        var created = _world.Add(shiftTypeId, date, instanceDesk, slots);
        var instance = _world.Db.ShiftInstances.Find(created.InstanceId)!;
        instance.Name = string.Empty;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        return created;
    }

    private PersonalTimelineService Service(AppDbContext db)
        => new(db, ResxStringLocalizer.RealResolver(db), new ResxStringLocalizer(), new PersonShiftWorld.PinnedDeskTenant(PersonShiftWorld.Own));

    private async Task<PersonalTimeline> TimelineAsync(int userId)
    {
        using var db = _world.ForDesk(PersonShiftWorld.Own);
        return await Service(db).GetTimelineAsync(userId, From, To);
    }

    private TimelineItem Shift(PersonalTimeline timeline) => timeline.Items.Single(i => i.Type == ItemType.Shift);

    // ---- shifts -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Shift_InHebrew_TitleAndHoursAreHebrew_OnAnInstanceStampedWithAnotherDesk()
    {
        AddUnnamed(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");

        var shift = Shift(await TimelineAsync(PersonShiftWorld.Viewer));

        shift.Title.Should().Be("משמרת — אחמש בוקר");
        shift.Metadata.Should().Be("8.0 שעות");
        shift.TimeRange.Should().Be("08:00 - 16:00");
    }

    [Fact]
    public async Task Shift_InEnglish_TitleAndHoursAreEnglish()
    {
        AddUnnamed(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var en = UiCulture.Set("en-US");

        var shift = Shift(await TimelineAsync(PersonShiftWorld.Viewer));

        shift.Title.Should().Be("Shift — manager morning");
        shift.Metadata.Should().Be("8.0 hours");
    }

    [Fact]
    public async Task Shift_AStandardType_IsNamedFromTheResx_NotByItsEnglishKey()
    {
        var type = _world.Db.ShiftTypes.Find(PersonShiftWorld.Normal)!;
        type.Key = ShiftType.KEY_MORNING;
        type.NameEn = null;
        type.NameHe = null;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        AddUnnamed(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");

        var shift = Shift(await TimelineAsync(PersonShiftWorld.Viewer));

        shift.Title.Should().Be("משמרת — " + ResxStringLocalizer.Raw("ShiftType_MORNING", "he-IL"));
        shift.Title.Should().NotContain("MORNING");
    }

    [Fact]
    public async Task Shift_AnInstanceName_StillWinsAsTheTitle()
    {
        var created = AddUnnamed(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var instance = _world.Db.ShiftInstances.Find(created.InstanceId)!;
        instance.Name = "ערב חג";
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        using var he = UiCulture.Set("he-IL");

        (await TimelineAsync(PersonShiftWorld.Viewer)).Items.Single().Title.Should().Be("משמרת — ערב חג");
    }

    [Fact]
    public async Task Shift_ReadForTheViewersDesk_NotTheInstancesDesk()
    {
        _world.Db.CompanyLocalizationOverrides.AddRange(
            new CompanyLocalizationOverride { CompanyId = PersonShiftWorld.Own, Culture = "he-IL", ResourceKey = "P009_M1", OverrideValue = "בוקר של הדסק שלי" },
            new CompanyLocalizationOverride { CompanyId = PersonShiftWorld.Hq, Culture = "he-IL", ResourceKey = "P009_M1", OverrideValue = "בוקר של המטה" });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
        AddUnnamed(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");

        (await TimelineAsync(PersonShiftWorld.Viewer)).Items.Single().Title.Should().Be("משמרת — בוקר של הדסק שלי");
    }

    [Fact]
    public async Task Shift_WithATrainee_SaysTrainingInTheViewersLanguage()
    {
        var created = AddUnnamed(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Own, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var slot = _world.Db.ShiftAssignments.Find(created.SlotIds[0])!;
        slot.TraineeUserId = PersonShiftWorld.Trainee;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        using (UiCulture.Set("he-IL"))
            Shift(await TimelineAsync(PersonShiftWorld.Viewer)).Metadata.Should().Be("חפיפה: User 40");
        using (UiCulture.Set("en-US"))
            Shift(await TimelineAsync(PersonShiftWorld.Viewer)).Metadata.Should().Be("Training: User 40");
    }

    [Fact]
    public async Task Shadowing_TheTraineesItem_IsLocalized()
    {
        var created = AddUnnamed(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        var slot = _world.Db.ShiftAssignments.Find(created.SlotIds[0])!;
        slot.TraineeUserId = PersonShiftWorld.Trainee;
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        using (UiCulture.Set("he-IL"))
        {
            var item = (await TimelineAsync(PersonShiftWorld.Trainee)).Items.Single(i => i.SubType == "shadowing");
            item.Title.Should().Be("משמרת — אחמש בוקר (חפיפה)");
            item.Metadata.Should().Be("חפיפה: User 20");
        }
        using (UiCulture.Set("en-US"))
        {
            var item = (await TimelineAsync(PersonShiftWorld.Trainee)).Items.Single(i => i.SubType == "shadowing");
            item.Title.Should().Be("Shift — manager morning (Shadowing)");
            item.Metadata.Should().Be("Shadowing: User 20");
        }
    }

    // ---- vacations, on-duty, chores ---------------------------------------------------------------------------------

    private void SeedOtherItems()
    {
        _world.Db.TimeOffRequests.AddRange(
            new TimeOffRequest { CompanyId = PersonShiftWorld.Own, UserId = PersonShiftWorld.Viewer, StartDate = PersonShiftWorld.Day(3), EndDate = PersonShiftWorld.Day(4), Type = TimeOffType.Vacation, Status = RequestStatus.Approved },
            new TimeOffRequest { CompanyId = PersonShiftWorld.Own, UserId = PersonShiftWorld.Viewer, StartDate = PersonShiftWorld.Day(5), EndDate = PersonShiftWorld.Day(5), Type = TimeOffType.After, Status = RequestStatus.Approved },
            new TimeOffRequest { CompanyId = PersonShiftWorld.Own, UserId = PersonShiftWorld.Viewer, StartDate = PersonShiftWorld.Day(6), EndDate = PersonShiftWorld.Day(6), Type = TimeOffType.DayAt, Label = "תל אביב", Status = RequestStatus.Approved },
            new TimeOffRequest { CompanyId = PersonShiftWorld.Own, UserId = PersonShiftWorld.Viewer, StartDate = PersonShiftWorld.Day(7), EndDate = PersonShiftWorld.Day(7), Type = TimeOffType.DayAt, Status = RequestStatus.Approved });
        _world.Db.OnDuties.AddRange(
            new OnDuty { UserId = PersonShiftWorld.Viewer, Date = PersonShiftWorld.Day(8), Type = OnDutyType.Hakam },
            new OnDuty { UserId = PersonShiftWorld.Viewer, Date = PersonShiftWorld.Day(9), Type = OnDutyType.Lead });
        _world.Db.Chores.Add(new Chore { CompanyId = PersonShiftWorld.Own, UserId = PersonShiftWorld.Viewer, Date = PersonShiftWorld.Day(10), Title = "Sweep" });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private static TimelineItem On(PersonalTimeline timeline, int day) => timeline.Items.Single(i => i.Date == PersonShiftWorld.Day(day));

    [Fact]
    public async Task OtherItems_InHebrew_AreHebrew()
    {
        SeedOtherItems();
        using var he = UiCulture.Set("he-IL");

        var timeline = await TimelineAsync(PersonShiftWorld.Viewer);

        On(timeline, 3).Title.Should().Be("חופשה");
        On(timeline, 3).Metadata.Should().Be("2 ימים");
        On(timeline, 5).Title.Should().Be("אפטר");
        On(timeline, 5).Metadata.Should().Be("יום אחד");
        On(timeline, 6).Title.Should().Be("יום תל אביב");
        On(timeline, 7).Title.Should().Be("יום");
        On(timeline, 8).Title.Should().Be("כוננות חק״מכו");
        On(timeline, 9).Title.Should().Be("כוננות מובילתו");
        On(timeline, 10).Title.Should().Be("מטלה: Sweep");
    }

    [Fact]
    public async Task OtherItems_InEnglish_KeepTodaysWording()
    {
        SeedOtherItems();
        using var en = UiCulture.Set("en-US");

        var timeline = await TimelineAsync(PersonShiftWorld.Viewer);

        On(timeline, 3).Title.Should().Be("Vacation");
        On(timeline, 3).Metadata.Should().Be("2 days");
        On(timeline, 5).Title.Should().Be("After");
        On(timeline, 5).Metadata.Should().Be("1 day");
        On(timeline, 6).Title.Should().Be("תל אביב day");
        On(timeline, 7).Title.Should().Be("Day");
        On(timeline, 8).Title.Should().Be("On-Duty Hakam");
        On(timeline, 9).Title.Should().Be("On-Duty Lead");
        On(timeline, 10).Title.Should().Be("Chore: Sweep");
    }

    [Fact]
    public async Task InHebrew_NoEnglishLiteralSurvives_AnywhereOnTheTimeline()
    {
        SeedOtherItems();
        AddUnnamed(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");

        var timeline = await TimelineAsync(PersonShiftWorld.Viewer);

        var text = string.Join(" | ", timeline.Items.Select(i => i.Title + " / " + i.Metadata));
        foreach (var literal in new[] { "Shift", "Training", "hours", "Vacation", "On-Duty", "Shadowing", " day", " days" })
            text.Should().NotContain(literal);
    }

    [Fact]
    public async Task Stats_AndOrdering_AreUnchanged()
    {
        SeedOtherItems();
        AddUnnamed(PersonShiftWorld.Normal, PersonShiftWorld.Day(2), PersonShiftWorld.Hq, (PersonShiftWorld.Viewer, PersonShiftWorld.Own));
        using var he = UiCulture.Set("he-IL");

        var timeline = await TimelineAsync(PersonShiftWorld.Viewer);

        timeline.Items.Select(i => i.Date).Should().BeInAscendingOrder();
        timeline.Stats.ShiftCount.Should().Be(1);
        timeline.Stats.ShiftHours.Should().BeApproximately(8.0, 0.01);
        timeline.Stats.VacationCount.Should().Be(4);
        timeline.Stats.OnDutyCount.Should().Be(2);
        timeline.Stats.ChoreCount.Should().Be(1);
    }
}
