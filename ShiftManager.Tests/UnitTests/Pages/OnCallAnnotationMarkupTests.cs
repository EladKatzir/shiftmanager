using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// OD-01: the markup of the On-Call grid, rendered through the real grid view after the real page model, mode configuration
/// and grid builder (<see cref="OnCallPageKit"/> + <see cref="RazorPartialRenderer"/>). Switch ON: the grid root names
/// <c>onduty:{area}</c>; each duty row is a <c>duty</c> anchor whose target is the duty TypeValue, writable exactly for an
/// on-call editor; the header is an anchor; a stored text and a note count are drawn; a duty chip is untouched by them. Switch
/// OFF: the markup holds nothing of the annotation surface, and stored annotations change not one byte of it.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class OnCallAnnotationMarkupTests : IDisposable
{
    private const string GridView = "~/Pages/Shared/Components/ExcelCalendarTable/Default.cshtml";
    private static readonly DateOnly D = W.D;
    private static readonly CalendarRef Area1 = CalendarRef.OnDuty(W.Area1);

    private readonly RazorPartialRenderer _host;
    private readonly CalendarAnnotationWorld _world = W.Create();

    public OnCallAnnotationMarkupTests(RazorPartialRenderer host) => _host = host;

    public void Dispose() => _world.Dispose();

    private async Task SeedAsync(bool withAnnotations)
    {
        await _world.SeedPersonasAsync();
        _world.Db.OnDuties.Add(new OnDuty { UserId = W.Alice, Type = OnDutyType.Hakam, Date = D, CreatedBy = W.Owner });
        if (withAnnotations)
        {
            var service = new CalendarAnnotationService(_world.Db, new W.FixedTime(D));
            await service.SaveFreeTextAsync(new CellAnchor(Area1, AnnotationAnchorKind.DutySlot, D, 0), "Backup if Noa sick", 0, W.POwner);
            await service.SaveFreeTextAsync(new CellAnchor(Area1, AnnotationAnchorKind.DateHeader, D, 0), "Holiday week", 0, W.POwner);
            await service.CreateNoteAsync(new CellAnchor(Area1, AnnotationAnchorKind.DutySlot, D, 1), "call the base first", W.PEmployee);
        }
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
    }

    private async Task<string> HtmlAsync(int persona, bool switchOn = true)
    {
        using var page = new OnCallPageKit(_world, persona, switchOn);
        var (model, _) = await page.RenderAsync();
        return await _host.RenderAsync(GridView, model.CalendarData);
    }

    private static string RowOpenTag(string html, string rowId)
    {
        var m = Regex.Match(html, "<tr data-row-id=\"" + Regex.Escape(rowId) + "\"[^>]*>", RegexOptions.Singleline);
        m.Success.Should().BeTrue("row {0} must be drawn", rowId);
        return m.Value;
    }

    private static string CellHtml(string html, string rowId, DateOnly date)
    {
        var m = Regex.Match(html, "<td [^>]*data-row-id=\"" + Regex.Escape(rowId) + "\"[^>]*data-date=\""
            + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "\".*?</td>", RegexOptions.Singleline);
        m.Success.Should().BeTrue("the grid has a cell {0} / {1}", rowId, date);
        return m.Value;
    }

    [Fact]
    public async Task SwitchOn_TheGridRootNamesTheArea_AndEveryDutyRowIsADutyAnchor()
    {
        await SeedAsync(withAnnotations: true);

        var html = await HtmlAsync(W.POnDutyManager);

        html.Should().Contain("data-annotation-scope=\"onduty:1\"").And.Contain("data-annotations-enabled");
        foreach (var (row, target) in new[] { ("dutytype-0", 0), ("dutytype-1", 1), ("dutytype-5", 5) })
        {
            var tag = RowOpenTag(html, row);
            tag.Should().Contain("data-anchor-kind=\"duty\"").And.Contain($"data-anchor-target=\"{target}\"")
                .And.Contain("data-anchor-writable=\"true\"");
        }
        html.Should().NotContain("dutytype-6", "the retired custom type has no row");
    }

    [Fact]
    public async Task SwitchOn_ARowIsWritableOnlyForAnOnCallEditor_AndTheHeaderFollows()
    {
        await SeedAsync(withAnnotations: true);

        var trainee = await HtmlAsync(W.PTrainee);
        var editor = await HtmlAsync(W.PEmployee);

        RowOpenTag(trainee, "dutytype-0").Should().Contain("data-anchor-writable=\"false\"");
        Regex.IsMatch(trainee, "cal-annot--header[^>]*data-anchor-writable=\"true\"").Should().BeFalse("a Trainee's header is read-only");
        Regex.IsMatch(editor, "cal-annot--header[^>]*data-anchor-writable=\"true\"").Should().BeTrue();
        RowOpenTag(editor, "dutytype-0").Should().Contain("data-anchor-writable=\"true\"");
    }

    [Fact]
    public async Task SwitchOn_TheSlotTextAndTheHeaderTextAreDrawn_TheNoteCountOnItsOwnDuty_AndTheChipIsUntouched()
    {
        await SeedAsync(withAnnotations: true);

        var html = await HtmlAsync(W.PEmployee);

        var hakam = CellHtml(html, "dutytype-0", D);
        hakam.Should().Contain("<bdi class=\"cal-annot__text\">Backup if Noa sick</bdi>");
        hakam.Should().Contain("data-user-id=\"" + W.Alice + "\"", "the assignee chip is still drawn in the same cell");
        hakam.Should().Contain("excel-calendar__remove-btn", "the chip's remove button is the page's own, as before");
        var lead = CellHtml(html, "dutytype-1", D);
        Regex.Match(lead, "class=\"cal-notes-marker\"[^>]*>(\\d+)</button>").Groups[1].Value.Should().Be("1");
        Regex.IsMatch(hakam, "cal-notes-marker").Should().BeFalse("the note belongs to Lead's slot");
        html.Should().Contain("<bdi class=\"cal-annot__text\" aria-hidden=\"true\">Holiday week</bdi>");
    }

    [Fact]
    public async Task SwitchOff_TheMarkupHoldsNoAnnotationSurface_AndStoredAnnotationsChangeNotOneByte()
    {
        await SeedAsync(withAnnotations: true);
        var withStored = await HtmlAsync(W.POnDutyManager, switchOn: false);
        _world.Db.CalendarFreeTexts.RemoveRange(_world.Db.CalendarFreeTexts);
        _world.Db.CalendarCellNotes.RemoveRange(_world.Db.CalendarCellNotes);
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();
        var withoutStored = await HtmlAsync(W.POnDutyManager, switchOn: false);

        withStored.Should().Be(withoutStored, "with the switch off the stored annotations never reach the page");
        foreach (var marker in new[] { "cal-annot", "data-anchor-", "data-annotation", "cal-notes-marker", "cal-ctx-ind" })
            withStored.Should().NotContain(marker);
        withStored.Should().Contain("data-row-id=\"dutytype-0\"", "the grid itself is drawn as before");
    }

    [Fact]
    public async Task SwitchOn_TheLegacyPersonNoteBadges_AreStillThere_ForThePeopleOnDuty()
    {
        // B = the person's Quick Entry text (a chip of the cell), C = an Overview note of the viewer's desk (the clipboard badge).
        await SeedAsync(withAnnotations: true);
        _world.Db.CalendarTextEntries.AddRange(
            new CalendarTextEntry { UserId = W.Alice, Date = D, Text = "legacy B text", CompanyId = W.Desk1, CreatedByUserId = W.Owner,
                EntryType = CalendarTextEntryType.QuickEntry },
            new CalendarTextEntry { UserId = W.Alice, Date = D, Text = "legacy C note", CompanyId = W.Desk1, CreatedByUserId = W.Owner,
                EntryType = CalendarTextEntryType.OverviewNote });
        await _world.Db.SaveChangesAsync();
        _world.Db.ChangeTracker.Clear();

        var on = CellHtml(await HtmlAsync(W.PEmployee, switchOn: true), "dutytype-0", D);
        var off = CellHtml(await HtmlAsync(W.PEmployee, switchOn: false), "dutytype-0", D);

        foreach (var cell in new[] { on, off })
        {
            cell.Should().Contain("class=\"excel-calendar__text-entry\" title=\"legacy B text\"");
            cell.Should().Contain("excel-calendar__badge--note\" title=\"legacy C note\"");
        }
    }
}
