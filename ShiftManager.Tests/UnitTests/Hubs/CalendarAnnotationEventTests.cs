using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Tests.UnitTests.Hubs;

/// <summary>
/// FND-05 (05 §10, NT-27): the realtime publisher sends the content-free annotation events under their own names —
/// distinct from every existing event — to the calendar's EXISTING group (a tab level shares its calendar's group).
/// </summary>
public sealed class CalendarAnnotationEventTests
{
    private static (CalendarNotificationService Service, List<(string Group, string Method, object?[] Args)> Sent) Publisher()
    {
        var sent = new List<(string, string, object?[])>();
        var hub = new Mock<IHubContext<CalendarHub>>();
        hub.Setup(h => h.Clients.Group(It.IsAny<string>())).Returns<string>(group =>
        {
            var proxy = new Mock<IClientProxy>();
            proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
                .Callback<string, object?[], CancellationToken>((method, args, _) => sent.Add((group, method, args)))
                .Returns(Task.CompletedTask);
            return proxy.Object;
        });
        return (new CalendarNotificationService(hub.Object, NullLogger<CalendarNotificationService>.Instance), sent);
    }

    [Fact]
    public async Task AnnotationChanged_IsSentUnderItsOwnName_WithExactlyTheContentFreeFields()
    {
        var (service, sent) = Publisher();
        var evt = new CalendarAnnotationChangedEvent("shifts:1:1:tab2", "shifts:1:1", 2, "slot",
            new DateOnly(2026, 12, 13), 100, "note", 3, "edited");

        await service.NotifyAnnotationChangedAsync("shifts-1-1", evt);

        sent.Should().ContainSingle();
        sent[0].Group.Should().Be("shifts-1-1");
        sent[0].Method.Should().Be("AnnotationChanged");
        var frame = JsonSerializer.SerializeToElement(sent[0].Args.Single(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        frame.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "scopeKey", "calendarKey", "tabId", "anchorKind", "date", "targetId", "kind", "version", "changeType");
    }

    [Fact]
    public async Task AnnotationsBulkChanged_IsSentUnderItsOwnName()
    {
        var (service, sent) = Publisher();

        await service.NotifyAnnotationsBulkChangedAsync("chores-1",
            new AnnotationsBulkChangedEvent("chores:1", new DateOnly(2026, 12, 13), new DateOnly(2026, 12, 19)));

        sent.Should().ContainSingle();
        sent[0].Method.Should().Be("AnnotationsBulkChanged");
        sent[0].Group.Should().Be("chores-1");
    }

    [Theory]
    [InlineData("shifts:1:1", "shifts-1-1")]
    [InlineData("shifts:1:1:tab2", "shifts-1-1")]
    [InlineData("shifts:6:tech", "shifts-6-0")]
    [InlineData("shifts:6:tech:tab5", "shifts-6-0")]
    [InlineData("chores:3", "chores-3")]
    [InlineData("onduty:2", "oncall-2")]
    [InlineData("overview:7", "overview-7")]
    public void EveryCalendar_PublishesToTheGroupItsPageAlreadyJoins(string scopeKey, string group)
    {
        CalendarRef.TryParse(scopeKey, out var calendar).Should().BeTrue();

        CalendarGroups.For(calendar!).Should().Be(group);
    }

    [Fact]
    public void TheEventNames_DoNotCollideWithExistingEvents()
    {
        var existing = new[] { "AssignmentChanged", "CapacityChanged", "NoteChanged", "TextEntryChanged", "DayNoteChanged",
            "ChoreChanged", "OnCallChanged" };

        existing.Should().NotContain(new[] { "AnnotationChanged", "AnnotationsBulkChanged" });
    }
}
