using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11, C1 gap 7: the delete confirmation named only the tab's day notes. The Free Text and Cell Notes written on the tab
/// stay too (their tab link is cleared and they show read-only on All), so the message now counts them and says so. A tab without
/// notes gets the message it always had. Real resx strings, real SQLite.
/// </summary>
public sealed class ShiftTabDeleteImpactTests : IAsyncLifetime
{
    private K _kit = null!;
    private int _tab;
    private int _otherTab;

    public async Task InitializeAsync()
    {
        _kit = await K.CreateAsync();
        _tab = (await _kit.AddTabAsync(K.M1, K.J10, "Alpha", 0)).Id;
        _otherTab = (await _kit.AddTabAsync(K.M1, K.J10, "Beta", 1)).Id;
    }

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private static readonly DateOnly Day = new(2026, 12, 14);

    private static CalendarFreeText FreeText(int tabId, string text, int dayOffset) => new()
    {
        ScopeKey = $"shifts:{K.M1}:{K.J10}:tab{tabId}",
        CalendarKey = $"shifts:{K.M1}:{K.J10}",
        TabId = tabId,
        CalendarKind = AnnotationCalendarKind.Shifts,
        MoleculeId = K.M1,
        JobTypeId = K.J10,
        AnchorKind = AnnotationAnchorKind.DateHeader,
        Date = Day.AddDays(dayOffset),
        TargetId = 0,
        Text = text,
        Version = 1,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private static CalendarCellNote CellNote(int tabId, int dayOffset, bool deleted = false) => new()
    {
        ScopeKey = $"shifts:{K.M1}:{K.J10}:tab{tabId}",
        CalendarKey = $"shifts:{K.M1}:{K.J10}",
        TabId = tabId,
        CalendarKind = AnnotationCalendarKind.Shifts,
        MoleculeId = K.M1,
        JobTypeId = K.J10,
        AnchorKind = AnnotationAnchorKind.DateHeader,
        Date = Day.AddDays(dayOffset),
        TargetId = 0,
        Text = "note",
        Version = 1,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
        DeletedAt = deleted ? DateTime.UtcNow : null
    };

    private async Task<string> MessageAsync(int tabId)
    {
        _kit.Db.ChangeTracker.Clear();
        var page = _kit.Page(new[] { K.M1 }, localizer: new ResxStringLocalizer());
        var result = await page.OnGetCheckTabUsageAsync(tabId);
        var json = result.Should().BeOfType<JsonResult>().Subject;
        var message = json.Value!.GetType().GetProperty("message")!.GetValue(json.Value) as string;
        return message!;
    }

    private static string Base() =>
        string.Format(CultureInfo.CurrentCulture, new ResxStringLocalizer()["Tabs_DeleteConfirm"].Value, "Alpha", 0, 0, 0, 0);

    [Fact]
    public async Task ATabWithNotes_SaysHowManyStay()
    {
        using var _ = UiCulture.Set("en-US");
        _kit.Db.CalendarFreeTexts.AddRange(FreeText(_tab, "hello", 0), FreeText(_tab, "", 1));
        _kit.Db.CalendarCellNotes.Add(CellNote(_tab, 2));
        await _kit.Db.SaveChangesAsync();

        var message = await MessageAsync(_tab);

        message.Should().StartWith(Base(), "the existing message is kept");
        message.Should().Contain("2 calendar note(s) written on this tab stay, read-only, on the All view.");
    }

    [Fact]
    public async Task ATabWithoutNotes_GetsTheUnchangedMessage()
    {
        using var _ = UiCulture.Set("en-US");

        (await MessageAsync(_tab)).Should().Be(Base());
    }

    [Fact]
    public async Task AFreeTextWithEmptyText_IsNotCounted()
    {
        using var _ = UiCulture.Set("en-US");
        _kit.Db.CalendarFreeTexts.Add(FreeText(_tab, "", 0));
        await _kit.Db.SaveChangesAsync();

        (await MessageAsync(_tab)).Should().Be(Base(), "a cleared text is nothing the person wrote");
    }

    [Fact]
    public async Task NotesOfAnotherTab_AndDeletedNotes_AreNotCounted()
    {
        using var _ = UiCulture.Set("en-US");
        _kit.Db.CalendarFreeTexts.Add(FreeText(_otherTab, "elsewhere", 0));
        _kit.Db.CalendarCellNotes.AddRange(CellNote(_otherTab, 1), CellNote(_tab, 2, deleted: true));
        await _kit.Db.SaveChangesAsync();

        (await MessageAsync(_tab)).Should().Be(Base(), "only live notes written on THIS tab stay with it");
    }
}
