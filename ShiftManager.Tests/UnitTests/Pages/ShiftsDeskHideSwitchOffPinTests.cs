using System.Globalization;
using System.Text;
using FluentAssertions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-07: with FF_CALENDAR_ANNOTATIONS OFF the per-desk hide does not exist - the Shifts page (both views) is exactly what it is today even
/// when hide rows are stored, and it does not even read them (no extra query). The fingerprint is everything the page hands to its markup:
/// the rows (id, label, group, colour, every cell's chips) and the shift-type lists with their localized names.
/// </summary>
public sealed class ShiftsDeskHideSwitchOffPinTests : IDisposable
{
    private readonly W _world = W.Create();

    public void Dispose() => _world.Dispose();

    private static string Fingerprint(ShiftsModel model)
    {
        var sb = new StringBuilder();
        foreach (var row in model.CalendarData.Rows)
        {
            sb.Append(CultureInfo.InvariantCulture, $"row {row.Id}|{row.Label}|{row.GroupId}|{row.Color}|{row.SharedAcrossCalendars}\n");
            foreach (var (date, cell) in row.Cells.OrderBy(c => c.Key))
            {
                foreach (var a in cell.Assignments)
                    sb.Append(CultureInfo.InvariantCulture, $"  {date:yyyy-MM-dd} {a.Id}|{a.Name}|{a.ShiftTypeId}|{a.UserId}\n");
            }
        }
        sb.Append(CultureInfo.InvariantCulture, $"types {string.Join(',', model.ShiftTypes.Select(st => st.Id))}\n");
        foreach (var (id, name) in model.LocalizedShiftTypeNames.OrderBy(n => n.Key))
            sb.Append(CultureInfo.InvariantCulture, $"name {id}={name}\n");
        return sb.ToString();
    }

    private async Task<string> FingerprintAsync(string mode, bool deskHide, bool switchOn, IDeskShiftVisibilityService? fake = null)
    {
        using var page = new ShiftsPageKit(_world, W.Owner, switchOn: switchOn, deskHide: deskHide, deskVisibility: fake);
        var model = page.Model(W.Molecule1, W.Alhut, mode: mode);
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        model.CurrentUserId = W.Owner;
        if (mode == "user")
            await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);
        else
            await model.BuildShiftBasedCalendarAsync(W.Molecule1, W.Alhut);
        return Fingerprint(model);
    }

    private void HideRows()
    {
        foreach (var id in new[] { W.SharedTactical, W.AlhutMorning, W.AlhutEvening, W.HomeShared })
        {
            _world.Db.DeskHiddenShiftTypes.Add(new DeskHiddenShiftType
            {
                CompanyId = W.Desk1,
                ShiftTypeId = id,
                HiddenByUserId = W.Owner,
                HiddenAt = DateTime.UtcNow
            });
        }
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    [Theory]
    [InlineData("shift")]
    [InlineData("user")]
    public async Task SwitchOff_HiddenRowsStillRender_BytesUnchanged(string mode)
    {
        var withoutHideRows = await FingerprintAsync(mode, deskHide: false, switchOn: false);
        withoutHideRows.Should().Contain("FND_SHARED_TACTICAL", "the fingerprint covers the rows the hide rows would remove");
        HideRows();

        var withHideRowsSwitchOff = await FingerprintAsync(mode, deskHide: true, switchOn: false);

        withHideRowsSwitchOff.Should().Be(withoutHideRows);
    }

    [Theory]
    [InlineData("shift")]
    [InlineData("user")]
    public async Task SwitchOn_TheSameHideRows_ChangeThePage_SoThePinAboveIsNotVacuous(string mode)
    {
        var withoutHideRows = await FingerprintAsync(mode, deskHide: false, switchOn: true);
        HideRows();

        var withHideRowsSwitchOn = await FingerprintAsync(mode, deskHide: true, switchOn: true);

        withHideRowsSwitchOn.Should().NotBe(withoutHideRows);
    }

    [Theory]
    [InlineData("shift")]
    [InlineData("user")]
    public async Task SwitchOff_ThePageDoesNotReadTheHideRows(string mode)
    {
        var service = new Mock<IDeskShiftVisibilityService>(MockBehavior.Strict);

        await FingerprintAsync(mode, deskHide: true, switchOn: false, fake: service.Object);

        service.VerifyNoOtherCalls();
    }
}
