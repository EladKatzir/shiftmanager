using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShiftManager.Tests.Helpers;
using Xunit;
using OverviewModel = ShiftManager.Pages.Calendar.OverviewModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// P0-11 (RD-02 item 9, AC-09): the audit row written when an Overview note (event/table C) is saved holds ids, the
/// date, the change type and the text LENGTH only, never the text. Audit readers are not necessarily readers of the
/// cell, so the note text must not be copied into a row they can see. (The Quick Entry create/delete audit
/// descriptions, tables A/B, still contain text; that is the separate ticket DEF-AUDTXT-AB and is not touched here.)
/// </summary>
public sealed class OverviewNoteAuditTests
{
    private static readonly DateOnly D = new(2026, 10, 14);

    [Theory]
    [InlineData(false, "created", "OverviewNoteCreated")]
    [InlineData(true, "updated", "OverviewNoteUpdated")]
    public async Task OverviewNoteSave_AuditDescription_HoldsIdsDateChangeTypeAndLengthOnly(
        bool noteAlreadyExisted, string expectedChangeType, string expectedAction)
    {
        const string text = "Dentist appointment 14:00";
        await using var h = await OverviewNoteSaveHarness.CreateAsync(noteAlreadyExisted);

        // Surrounding whitespace is trimmed before storing, so the recorded length is the stored text's length.
        var result = await h.Model.OnPostSaveNoteAsync(new OverviewModel.SaveNoteRequest
        {
            UserId = OverviewNoteSaveHarness.TargetUserId, Date = D, Note = $"  {text}  "
        });

        ((JsonResult)result).StatusCode.Should().BeNull("the save succeeded, so the audit step was reached");
        // The text is not lost: the (trimmed) note is what the page handed to the save call, once.
        h.TextEntries.Verify(
            s => s.SetOverviewNoteAsync(
                OverviewNoteSaveHarness.TargetUserId, D, OverviewNoteSaveHarness.CompanyId, text, OverviewNoteSaveHarness.CallerId),
            Times.Once);
        var entry = h.AuditEntries.Should().ContainSingle().Subject;
        entry.Action.Should().Be(expectedAction);
        entry.EntityType.Should().Be("CalendarTextEntry");
        entry.EntityId.Should().Be(OverviewNoteSaveHarness.SavedNoteId);
        entry.Details.Should().BeNull("the text must not travel in the details column either");
        entry.Description.Should().Be(
            $"{expectedChangeType} overview note {OverviewNoteSaveHarness.SavedNoteId} for Target " +
            $"({OverviewNoteSaveHarness.TargetUserId}) on 2026-10-14 ({text.Length} characters)");
    }

    [Theory]
    [InlineData("Dentist appointment 14:00")]
    [InlineData("רופא שיניים בשעה 14:00")]
    [InlineData("it's \"quoted\" and 'single'")]
    public async Task OverviewNoteSave_AuditRow_ContainsNoPartOfTheNote(string text)
    {
        await using var h = await OverviewNoteSaveHarness.CreateAsync();

        await h.Model.OnPostSaveNoteAsync(new OverviewModel.SaveNoteRequest
        {
            UserId = OverviewNoteSaveHarness.TargetUserId, Date = D, Note = text
        });

        // The text is not lost: the page handed it to the save call, once (the audit row simply does not copy it).
        h.TextEntries.Verify(
            s => s.SetOverviewNoteAsync(
                OverviewNoteSaveHarness.TargetUserId, D, OverviewNoteSaveHarness.CompanyId, text, OverviewNoteSaveHarness.CallerId),
            Times.Once);
        var entry = h.AuditEntries.Should().ContainSingle().Subject;
        var everything = $"{entry.Action}|{entry.EntityType}|{entry.Description}|{entry.Details}";
        everything.Should().NotContain(text);
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 3))
        {
            everything.Should().NotContain(word, "no word of the note may be copied into the audit row");
        }
    }

    [Fact]
    public async Task OverviewNoteDelete_AuditDescription_HasNoText()
    {
        await using var h = await OverviewNoteSaveHarness.CreateAsync();

        await h.Model.OnPostSaveNoteAsync(new OverviewModel.SaveNoteRequest
        {
            UserId = OverviewNoteSaveHarness.TargetUserId, Date = D, Note = ""
        });

        var entry = h.AuditEntries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("OverviewNoteDeleted");
        entry.Description.Should().Be(
            $"Deleted overview note for Target ({OverviewNoteSaveHarness.TargetUserId}) on 2026-10-14");
    }
}
