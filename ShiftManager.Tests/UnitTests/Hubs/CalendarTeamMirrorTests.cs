using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Hubs;

/// <summary>
/// FX-2 round 3 (Team realtime): whatever the server sends to a desk's <c>overview-{c}</c> group is sent, in the same call, to that
/// desk's <c>team-{c}</c> group too - shift / leave overlays, note and annotation events alike - so the Team page, which shows the same
/// desk's data read-only, refreshes live. Only while FF_CALENDAR_ANNOTATIONS is on (the hub refuses a Team join otherwise), never for
/// any other group, free text is stripped from the copy (the Team page only refreshes on an event, it never reads one), and a failing
/// copy never breaks the primary send. Real <see cref="CalendarNotificationService"/> over a recording <c>IHubContext</c>.
/// </summary>
public sealed class CalendarTeamMirrorTests
{
    private static readonly DateOnly Day = new(2026, 12, 20);

    private static (CalendarNotificationService Service, List<(string Group, string Method, object?[] Args)> Sent) Publisher(
        bool? switchOn, Func<string, bool>? failFor = null)
    {
        var sent = new List<(string, string, object?[])>();
        var hub = new Mock<IHubContext<CalendarHub>>();
        hub.Setup(h => h.Clients.Group(It.IsAny<string>())).Returns<string>(group =>
        {
            var proxy = new Mock<IClientProxy>();
            proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
                .Callback<string, object?[], CancellationToken>((method, args, _) => sent.Add((group, method, args)))
                .Returns<string, object?[], CancellationToken>((_, _, _) =>
                    failFor is not null && failFor(group) ? Task.FromException(new InvalidOperationException("dead")) : Task.CompletedTask);
            return proxy.Object;
        });
        IAnnotationFeature? feature = null;
        if (switchOn is bool on)
        {
            var mock = new Mock<IAnnotationFeature>();
            mock.Setup(f => f.IsEnabledAsync()).ReturnsAsync(on);
            feature = mock.Object;
        }
        return (new CalendarNotificationService(hub.Object, NullLogger<CalendarNotificationService>.Instance, feature), sent);
    }

    private static CalendarAssignmentChangedEvent Assignment() => new(0, 7, null, Day, 3, string.Empty, "updated");

    [Fact]
    public async Task AnOverviewSend_AlsoGoesToTheTeamGroup_WhenTheSwitchIsOn()
    {
        var (service, sent) = Publisher(switchOn: true);
        var evt = Assignment();

        await service.NotifyAssignmentChangedAsync("overview-12", evt);

        sent.Select(s => s.Group).Should().Equal("overview-12", "team-12");
        sent.Should().OnlyContain(s => s.Method == "AssignmentChanged");
        // The same event, minus the person (round 4: the Team page lists fewer people than the Overview, so no person id travels).
        sent[1].Args.Should().ContainSingle().Which.Should().Be(evt with { UserId = null });
    }

    [Fact]
    public async Task EveryEventKindOfTheOverviewGroup_IsMirrored()
    {
        var (service, sent) = Publisher(switchOn: true);

        await service.NotifyAssignmentChangedAsync("overview-5", Assignment());
        await service.NotifyChoreChangedAsync("overview-5", new CalendarChoreChangedEvent(1, 7, Day, 0, string.Empty, "updated"));
        await service.NotifyNoteChangedAsync("overview-5", new CalendarNoteChangedEvent(7, Day, "secret text", "updated"));
        await service.NotifyTextEntryChangedAsync("overview-5", new CalendarTextEntryChangedEvent(1, 7, Day, "secret text", "created"));
        await service.NotifyDayNoteChangedAsync("overview-5", new CalendarDayNoteChangedEvent(1, 1, null, null, Day, "created"));
        await service.NotifyAnnotationChangedAsync("overview-5", new CalendarAnnotationChangedEvent("overview:5", "overview:5", null, "header", Day, 0, "note", 1, "edited"));
        await service.NotifyAnnotationsBulkChangedAsync("overview-5", new AnnotationsBulkChangedEvent("overview:5", Day, Day));

        sent.Where(s => s.Group == "team-5").Select(s => s.Method).Should().Equal(
            sent.Where(s => s.Group == "overview-5").Select(s => s.Method), "one copy of each, in the same order");
        sent.Count(s => s.Group == "team-5").Should().Be(7);
    }

    [Fact]
    public async Task TheCopy_CarriesNoFreeText()
    {
        var (service, sent) = Publisher(switchOn: true);

        await service.NotifyNoteChangedAsync("overview-5", new CalendarNoteChangedEvent(7, Day, "secret text", "updated"));
        await service.NotifyTextEntryChangedAsync("overview-5", new CalendarTextEntryChangedEvent(1, 7, Day, "secret text", "created"));

        ((CalendarNoteChangedEvent)sent.Single(s => s.Group == "overview-5" && s.Method == "NoteChanged").Args[0]!).Note.Should().Be("secret text", "the Overview copy is unchanged");
        ((CalendarNoteChangedEvent)sent.Single(s => s.Group == "team-5" && s.Method == "NoteChanged").Args[0]!).Note.Should().BeNull();
        ((CalendarTextEntryChangedEvent)sent.Single(s => s.Group == "team-5" && s.Method == "TextEntryChanged").Args[0]!).Text.Should().BeNull();
    }

    [Fact]
    public async Task TheAnnotationCopy_IsAddressedToTheTeamGrid_SoItsOwnAnnotationModulePatchesTheCell()
    {
        // The Team page's grid shows the desk's Overview scope under the calendar key team:{desk}; the client level filter compares the
        // event's CalendarKey with the page's, so a copy that kept overview:{desk} would be ignored there. The scope (the level) is kept.
        var (service, sent) = Publisher(switchOn: true);
        var changed = new CalendarAnnotationChangedEvent("overview:5", "overview:5", null, "header", Day, 0, "note", 3, "edited");
        var bulk = new AnnotationsBulkChangedEvent("overview:5", Day, Day.AddDays(6));

        await service.NotifyAnnotationChangedAsync("overview-5", changed);
        await service.NotifyAnnotationsBulkChangedAsync("overview-5", bulk);

        ((CalendarAnnotationChangedEvent)sent.Single(s => s.Group == "overview-5" && s.Method == "AnnotationChanged").Args[0]!).Should().Be(changed, "the Overview copy is untouched");
        ((AnnotationsBulkChangedEvent)sent.Single(s => s.Group == "overview-5" && s.Method == "AnnotationsBulkChanged").Args[0]!).Should().Be(bulk);
        ((CalendarAnnotationChangedEvent)sent.Single(s => s.Group == "team-5" && s.Method == "AnnotationChanged").Args[0]!)
            .Should().Be(changed with { CalendarKey = "team:5" });
        ((AnnotationsBulkChangedEvent)sent.Single(s => s.Group == "team-5" && s.Method == "AnnotationsBulkChanged").Args[0]!)
            .Should().Be(bulk with { CalendarKey = "team:5" });
    }

    // ---- round 4 (re-review I-A / SEC-1): the Team page lists fewer people than the Overview, so the copy names no person ----------

    private const int HiddenPerson = 48151;

    [Fact]
    public async Task NoPersonId_ReachesTheTeamGroup_InAnyEventKind()
    {
        var (service, sent) = Publisher(switchOn: true);

        await service.NotifyAssignmentChangedAsync("overview-5", new CalendarAssignmentChangedEvent(11, HiddenPerson, "Dana Levi", Day, 3, "Night", "unassigned"));
        await service.NotifyChoreChangedAsync("overview-5", new CalendarChoreChangedEvent(12, HiddenPerson, Day, 4, "Dishes", "assigned"));
        await service.NotifyNoteChangedAsync("overview-5", new CalendarNoteChangedEvent(HiddenPerson, Day, "t", "updated"));
        await service.NotifyTextEntryChangedAsync("overview-5", new CalendarTextEntryChangedEvent(13, HiddenPerson, Day, "t", "created"));
        await service.NotifyOnCallChangedAsync("overview-5", new CalendarOnCallChangedEvent(14, HiddenPerson, HiddenPerson + 1, Day, 5, "Duty", "updated"));
        await service.NotifyAnnotationChangedAsync("overview-5", new CalendarAnnotationChangedEvent("overview:5", "overview:5", null, "person", Day, HiddenPerson, "note", 2, "created"));

        var copies = sent.Where(s => s.Group == "team-5").ToList();
        copies.Should().NotBeEmpty();
        foreach (var copy in copies)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(copy.Args);
            json.Should().NotContain(HiddenPerson.ToString(System.Globalization.CultureInfo.InvariantCulture), copy.Method + " must not carry a person id");
            json.Should().NotContain((HiddenPerson + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), copy.Method);
            json.Should().NotContain("Dana", copy.Method + " must not carry a name");
        }
        // The Overview copies are unchanged (they still name the person: that audience may see the Overview roster).
        sent.Count(s => s.Group == "overview-5" && System.Text.Json.JsonSerializer.Serialize(s.Args).Contains("48151")).Should().Be(6);
    }

    [Fact]
    public async Task ThePersonFieldsOfTheCopies_AreBlank_TheRestIsTheSameEvent()
    {
        var (service, sent) = Publisher(switchOn: true);
        var assignment = new CalendarAssignmentChangedEvent(11, HiddenPerson, "Dana Levi", Day, 3, "Night", "unassigned");
        var chore = new CalendarChoreChangedEvent(12, HiddenPerson, Day, 4, "Dishes", "assigned");
        var note = new CalendarNoteChangedEvent(HiddenPerson, Day, "t", "updated");
        var entry = new CalendarTextEntryChangedEvent(13, HiddenPerson, Day, "t", "created");

        await service.NotifyAssignmentChangedAsync("overview-5", assignment);
        await service.NotifyChoreChangedAsync("overview-5", chore);
        await service.NotifyNoteChangedAsync("overview-5", note);
        await service.NotifyTextEntryChangedAsync("overview-5", entry);

        object Copy(string method) => sent.Single(s => s.Group == "team-5" && s.Method == method).Args[0]!;
        Copy("AssignmentChanged").Should().Be(assignment with { UserId = null, UserDisplayName = null });
        Copy("ChoreChanged").Should().Be(chore with { UserId = null });
        Copy("NoteChanged").Should().Be(note with { UserId = 0, Note = null });
        Copy("TextEntryChanged").Should().Be(entry with { UserId = 0, Text = null });
    }

    [Fact]
    public async Task APersonCellAnnotation_IsMirroredAsAContentFreeRefreshOfThatDay_NotAsACellEvent()
    {
        var (service, sent) = Publisher(switchOn: true);
        var evt = new CalendarAnnotationChangedEvent("overview:5", "overview:5", 9, "person", Day, HiddenPerson, "freeText", 4, "saved");

        await service.NotifyAnnotationChangedAsync("overview-5", evt);

        sent.Where(s => s.Group == "overview-5").Should().ContainSingle().Which.Args[0].Should().Be(evt, "the Overview audience gets the cell event");
        var copies = sent.Where(s => s.Group == "team-5").ToList();
        copies.Should().ContainSingle();
        copies[0].Method.Should().Be("AnnotationsBulkChanged");
        copies[0].Args[0].Should().Be(new AnnotationsBulkChangedEvent("team:5", Day, Day));
    }

    [Theory]
    [InlineData("header", 0)]
    [InlineData("slot", 31)]
    [InlineData("duty", 17)]
    public async Task AHeaderSlotOrDutyAnnotation_StaysACellEvent_OfTheTeamGrid(string anchorKind, int target)
    {
        var (service, sent) = Publisher(switchOn: true);
        var evt = new CalendarAnnotationChangedEvent("overview:5", "overview:5", null, anchorKind, Day, target, "note", 1, "edited");

        await service.NotifyAnnotationChangedAsync("overview-5", evt);

        var copy = sent.Single(s => s.Group == "team-5");
        copy.Method.Should().Be("AnnotationChanged");
        copy.Args[0].Should().Be(evt with { CalendarKey = "team:5" });
    }

    [Fact]
    public async Task SwitchOff_OrNoFeature_NothingIsMirrored()
    {
        foreach (bool? switchOn in new bool?[] { false, null })
        {
            var (service, sent) = Publisher(switchOn);
            await service.NotifyAssignmentChangedAsync("overview-12", Assignment());
            sent.Select(s => s.Group).Should().Equal("overview-12");
        }
    }

    [Theory]
    [InlineData("shifts-1-5")]
    [InlineData("chores-1")]
    [InlineData("oncall-1")]
    [InlineData("team-1")]
    [InlineData("overview-")]
    [InlineData("overview-x")]
    [InlineData("overview-0")]
    [InlineData("overview-12-3")]
    [InlineData("overviews-12")]
    public async Task OnlyAnOverviewGroup_IsMirrored(string group)
    {
        var (service, sent) = Publisher(switchOn: true);

        await service.NotifyAssignmentChangedAsync(group, Assignment());

        sent.Select(s => s.Group).Should().Equal(group);
    }

    [Fact]
    public async Task AFailingCopy_NeverBreaksThePrimarySend()
    {
        var (service, sent) = Publisher(switchOn: true, failFor: g => g.StartsWith("team-", StringComparison.Ordinal));

        var act = () => service.NotifyAssignmentChangedAsync("overview-12", Assignment());

        await act.Should().NotThrowAsync();
        sent.Select(s => s.Group).Should().Equal("overview-12", "team-12");
    }

    [Fact]
    public async Task AFailingPrimary_StillSurfacesItsError_AndSendsNoCopy()
    {
        var (service, sent) = Publisher(switchOn: true, failFor: g => g.StartsWith("overview-", StringComparison.Ordinal));

        var act = () => service.NotifyAssignmentChangedAsync("overview-12", Assignment());

        await act.Should().ThrowAsync<InvalidOperationException>("the callers' best-effort guards own that");
        sent.Select(s => s.Group).Should().Equal("overview-12");
    }

    [Fact]
    public async Task ABrokenSwitchRead_NeverBreaksThePrimarySend()
    {
        var sent = new List<string>();
        var hub = new Mock<IHubContext<CalendarHub>>();
        hub.Setup(h => h.Clients.Group(It.IsAny<string>())).Returns<string>(group =>
        {
            var proxy = new Mock<IClientProxy>();
            proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
                .Callback<string, object?[], CancellationToken>((_, _, _) => sent.Add(group)).Returns(Task.CompletedTask);
            return proxy.Object;
        });
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ThrowsAsync(new InvalidOperationException("db down"));
        var service = new CalendarNotificationService(hub.Object, NullLogger<CalendarNotificationService>.Instance, feature.Object);

        var act = () => service.NotifyAssignmentChangedAsync("overview-12", Assignment());

        await act.Should().NotThrowAsync();
        sent.Should().Equal("overview-12");
    }
}
