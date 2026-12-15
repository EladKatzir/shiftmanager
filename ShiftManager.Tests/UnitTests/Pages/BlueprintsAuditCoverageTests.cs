using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-05 (sweep Target 8): the four Blueprints writers that changed a shift definition for every desk wrote no audit row (only
/// the delete and the category handlers did). Create / rename / re-time / flags now each write ONE <c>AuditLogs</c> row with the
/// action <c>ShiftTypeCreated</c> / <c>ShiftTypeRenamed</c> / <c>ShiftTypeRetimed</c> / <c>ShiftTypeFlagsChanged</c> and a
/// description naming the shift type as <c>name (id)</c>; a refused edit writes none. Real SQLite and the real
/// <see cref="ShiftManager.Services.AuditLogService"/>.
/// </summary>
public sealed class BlueprintsAuditCoverageTests : IDisposable
{
    private readonly K _kit = K.Create();

    public void Dispose() => _kit.Dispose();

    private async Task<AuditLog> SingleAuditRowAsync(string action)
    {
        var rows = await _kit.AuditRowsAsync();
        rows.Should().ContainSingle($"exactly one audit row for one {action} action");
        var row = rows[0];
        row.Action.Should().Be(action);
        row.EntityType.Should().Be("ShiftType");
        row.UserId.Should().Be(K.EditorAll);
        return row;
    }

    [Fact]
    public async Task Create_WritesOneShiftTypeCreatedRow_NamingTheNewTypeAndItsId()
    {
        var model = _kit.Model(K.EditorAll);
        model.NewShiftNameEn = "Late";
        model.NewShiftNameHe = "מאוחר";
        model.NewShiftScope = ShiftScope.Molecule;
        model.NewShiftMoleculeId = K.Molecule1;
        model.NewShiftJobTypeId = K.Alhut;

        await model.OnPostCreateShiftTypeAsync();

        _kit.Db.ChangeTracker.Clear();
        var created = await _kit.Db.ShiftTypes.SingleAsync(st => st.NameEn == "Late");
        var row = await SingleAuditRowAsync("ShiftTypeCreated");
        row.EntityId.Should().Be(created.Id);
        row.Description.Should().Contain(string.Create(CultureInfo.InvariantCulture, $"Late ({created.Id})"));
    }

    [Fact]
    public async Task UpdateName_WritesOneShiftTypeRenamedRow()
    {
        var result = await _kit.Model(K.EditorAll).OnPostUpdateShiftNameAsync(
            new BlueprintsModel.UpdateShiftNameRequest { ShiftTypeId = K.StMorningAlhut, NameEn = "Dawn", NameHe = "שחר" });

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().BeNull();
        var row = await SingleAuditRowAsync("ShiftTypeRenamed");
        row.EntityId.Should().Be(K.StMorningAlhut);
        row.Description.Should().Contain("Dawn (10)");
    }

    [Fact]
    public async Task UpdateTimes_WritesOneShiftTypeRetimedRow()
    {
        var result = await _kit.Model(K.EditorAll).OnPostUpdateShiftTimesAsync(
            new BlueprintsModel.UpdateShiftTimesRequest { ShiftTypeId = K.StMorningAlhut, StartTime = "09:00", EndTime = "17:00" });

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().BeNull();
        var row = await SingleAuditRowAsync("ShiftTypeRetimed");
        row.EntityId.Should().Be(K.StMorningAlhut);
        row.Description.Should().Contain("Morning (10)").And.Contain("09:00").And.Contain("17:00");
    }

    [Fact]
    public async Task UpdateFlags_WritesOneShiftTypeFlagsChangedRow()
    {
        var result = await _kit.Model(K.EditorAll).OnPostUpdateShiftFlagsAsync(
            new BlueprintsModel.UpdateShiftFlagsRequest { ShiftTypeId = K.StMorningAlhut, IsBlocking = false, CountsTowardHourLimits = false });

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().BeNull();
        var row = await SingleAuditRowAsync("ShiftTypeFlagsChanged");
        row.EntityId.Should().Be(K.StMorningAlhut);
        row.Description.Should().Contain("Morning (10)");
    }

    [Fact]
    public async Task ARefusedEdit_WritesNoAuditRow()
    {
        // the Alhut-only editor may not touch the Text row: every writer is refused, none audits
        var model = () => _kit.Model(K.EditorAlhut);
        (await model().OnPostUpdateShiftNameAsync(new BlueprintsModel.UpdateShiftNameRequest { ShiftTypeId = K.StMorningText, NameEn = "x", NameHe = "y" }))
            .Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);
        (await model().OnPostUpdateShiftTimesAsync(new BlueprintsModel.UpdateShiftTimesRequest { ShiftTypeId = K.StMorningText, StartTime = "09:00", EndTime = "17:00" }))
            .Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);
        (await model().OnPostUpdateShiftFlagsAsync(new BlueprintsModel.UpdateShiftFlagsRequest { ShiftTypeId = K.StMorningText, IsBlocking = false }))
            .Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);

        (await _kit.AuditRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task EveryWriter_RefusesATypeOfAnotherMolecule_ChangesNothing_AndWritesNoAudit()
    {
        // M-3: EditorAll holds EditShiftTypes at Molecule 1 only; a Molecule 2 type id is posted to every writer
        _kit.AddShiftType(77, "M2_TYPE", K.Molecule2, K.Alhut, "Other");
        var model = () => _kit.Model(K.EditorAll);

        (await model().OnPostUpdateShiftNameAsync(new BlueprintsModel.UpdateShiftNameRequest { ShiftTypeId = 77, NameEn = "x", NameHe = "y" }))
            .Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);
        (await model().OnPostUpdateShiftTimesAsync(new BlueprintsModel.UpdateShiftTimesRequest { ShiftTypeId = 77, StartTime = "09:00", EndTime = "17:00" }))
            .Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);
        (await model().OnPostUpdateShiftFlagsAsync(new BlueprintsModel.UpdateShiftFlagsRequest { ShiftTypeId = 77, IsBlocking = false }))
            .Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);

        (await _kit.AuditRowsAsync()).Should().BeEmpty();
        var row = await _kit.Db.ShiftTypes.AsNoTracking().SingleAsync(st => st.Id == 77);
        row.NameEn.Should().Be("Other");
        row.Start.Should().Be(new TimeOnly(8, 0));
        row.End.Should().Be(new TimeOnly(16, 0));
    }

    [Theory]
    [InlineData("AuditAction_ShiftTypeRenamed")]
    [InlineData("AuditAction_ShiftTypeRetimed")]
    [InlineData("AuditAction_ShiftTypeFlagsChanged")]
    public void TheAuditViewerHasANameForTheNewActions_InBothLanguages(string key)
    {
        K.UseCulture("en-US");
        var english = K.RealLocalizer()[key];
        K.UseCulture("he-IL");
        var hebrew = K.RealLocalizer()[key];

        english.ResourceNotFound.Should().BeFalse();
        hebrew.ResourceNotFound.Should().BeFalse();
        hebrew.Value.Should().NotBe(english.Value);
    }
}
