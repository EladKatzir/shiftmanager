using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11, batch A1 (A.3.2, "Edit"): <c>OnPostUpdateShiftColorAsync</c>, the "Edit color" dialog's save. It mirrors the edit-times
/// handler: the type must exist, the caller must pass the same <c>EditShiftTypes</c> check (<see cref="ShiftManager.Services.ShiftTypeEditPolicy"/>:
/// scope, then job type), only a CUSTOM type may be coloured (409 for MORNING, HOME and the Tech types, whatever <c>RowColor</c> they
/// carry), and only a strict <c>#RRGGBB</c> is stored (400 for anything else; a smuggled declaration never reaches the column). A change
/// writes ONE <c>ShiftTypeColorChanged</c> audit row and clears the shift-type caches the way the other Blueprints writers do; a save that
/// changes nothing writes nothing. Real SQLite, the real grant service and audit service (<see cref="BlueprintsPageKit"/>).
/// </summary>
public sealed class BlueprintsShiftColorEditTests : IDisposable
{
    /// <summary>A person who holds EditShiftTypes at the whole Area 1 (not at a molecule), and the second area.</summary>
    private const int AreaEditor = 60, Area2 = 2;

    private readonly K _kit = K.Create();

    public void Dispose() => _kit.Dispose();

    private static JsonElement Body(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        return doc.RootElement.Clone();
    }

    private static int? Status(IActionResult result) => result.Should().BeOfType<JsonResult>().Subject.StatusCode;

    private Task<IActionResult> SaveAsync(int userId, int shiftTypeId, string? color, bool clear = false)
        => _kit.Model(userId).OnPostUpdateShiftColorAsync(
            new BlueprintsModel.UpdateShiftColorRequest { ShiftTypeId = shiftTypeId, Color = color, Clear = clear });

    /// <summary>The stored column, read fresh from the database.</summary>
    private async Task<string?> StoredColourAsync(int id)
    {
        _kit.Db.ChangeTracker.Clear();
        return (await _kit.Db.ShiftTypes.AsNoTracking().SingleAsync(s => s.Id == id)).RowColor;
    }

    /// <summary>Sets the colour column of one seeded type (a test's starting point).</summary>
    private void Paint(int id, string? rowColor)
    {
        _kit.Db.ChangeTracker.Clear();
        var st = _kit.Db.ShiftTypes.Single(s => s.Id == id);
        st.RowColor = rowColor;
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
    }

    private void AddType(int id, string key, ShiftScope scope, int? moleculeId, int? areaId, int? companyId, int? jobTypeId, string? rowColor = null)
    {
        _kit.Db.ShiftTypes.Add(new ShiftType
        {
            Id = id, Key = key, Scope = scope, MoleculeId = moleculeId, AreaId = areaId, CompanyId = companyId, JobTypeId = jobTypeId,
            NameEn = "Type " + id, NameHe = "סוג " + id, RowColor = rowColor,
            Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0)
        });
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
    }

    /// <summary>Area 2, and a person with EditShiftTypes at Area 1 only (the molecule-scoped editors of the kit cannot show the area step).</summary>
    private void AddAreaEditor()
    {
        _kit.Db.Areas.Add(new Area { Id = Area2, ProjectId = K.Project1, Name = "A2", DisplayName = "Area 2" });
        _kit.Db.Users.Add(new AppUser
        {
            Id = AreaEditor, CompanyId = K.DeskA, Email = "area-editor@bp.test", DisplayName = "Area editor", IsActive = true, DoesShifts = true,
            JobTypeId = K.Alhut, Role = UserRole.Employee, Rank = MilitaryRank.Seren
        });
        _kit.Db.SaveChanges();
        var typeId = GrantTypeSeed.GetGrantTypes().Single(g => g.Key == "EditShiftTypes").Id;
        _kit.Db.Grants.Add(new Grant { UserId = AreaEditor, GrantTypeId = typeId, AreaId = K.Area1, CanOwn = true });
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
    }

    private async Task NothingWrittenAsync()
    {
        (await _kit.AuditRowsAsync()).Should().BeEmpty("a refused or unchanged save writes no audit row");
        _kit.Cache.Verify(c => c.InvalidateMoleculeCache(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
        _kit.Cache.Verify(c => c.InvalidateAreaCache(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
        _kit.Cache.Verify(c => c.InvalidateCache(It.IsAny<int>()), Times.Never);
    }

    // ---- who may colour what -----------------------------------------------------------------------------------------

    [Fact]
    public async Task WithoutEditShiftTypes_IsRefused_403_AndNothingChanges()
    {
        Paint(K.StCustomAlhut, "#112233");

        var result = await SaveAsync(K.NoEdit, K.StCustomAlhut, "#FF0000");

        Status(result).Should().Be(403);
        Body(result).GetProperty("success").GetBoolean().Should().BeFalse();
        (await StoredColourAsync(K.StCustomAlhut)).Should().Be("#112233");
        await NothingWrittenAsync();
    }

    [Fact]
    public async Task ATypeOfAnotherMolecule_IsRefused_403()
    {
        // the editor holds EditShiftTypes at Molecule 1 only (the IDOR the plan calls out: an id from another molecule)
        _kit.AddShiftType(70, "CUSTOM_OTHER_MOLECULE", K.Molecule2, K.Alhut, "Other molecule");

        var result = await SaveAsync(K.EditorAll, 70, "#FF0000");

        Status(result).Should().Be(403);
        (await StoredColourAsync(70)).Should().BeNull();
        await NothingWrittenAsync();
    }

    [Fact]
    public async Task AnAreaTypeOfAnotherArea_IsRefused_403()
    {
        AddAreaEditor();
        AddType(71, "CUSTOM_OTHER_AREA", ShiftScope.Area, moleculeId: null, areaId: Area2, companyId: null, jobTypeId: K.Alhut);

        var result = await SaveAsync(AreaEditor, 71, "#FF0000");

        Status(result).Should().Be(403, "the editor's grant covers Area 1, not Area 2");
        (await StoredColourAsync(71)).Should().BeNull();
        await NothingWrittenAsync();
    }

    [Fact]
    public async Task ADeskTypeOfADeskOfAnotherMolecule_IsRefused_403()
    {
        // company-scoped: the editor's molecule grant covers the desks of Molecule 1 (DeskA, DeskB), not DeskM2 of Molecule 2
        AddType(72, "CUSTOM_OTHER_DESK", ShiftScope.Company, moleculeId: K.Molecule2, areaId: null, companyId: K.DeskM2, jobTypeId: K.Alhut);

        var result = await SaveAsync(K.EditorAll, 72, "#FF0000");

        Status(result).Should().Be(403);
        (await StoredColourAsync(72)).Should().BeNull();
        await NothingWrittenAsync();
    }

    [Fact]
    public async Task ARightMoleculeButAnotherJobType_IsRefused_403_ByTheEditPolicysJobTypeStep()
    {
        _kit.AddShiftType(73, "CUSTOM_TEXT_ONLY", K.Molecule1, K.Text, "Text only");

        var result = await SaveAsync(K.EditorAlhut, 73, "#FF0000");

        Status(result).Should().Be(403, "EditorAlhut may edit Alhut shift types only");
        (await StoredColourAsync(73)).Should().BeNull();
        await NothingWrittenAsync();
    }

    [Fact]
    public async Task AnUnknownId_ReportsFailure_AndWritesNothing()
    {
        var result = await SaveAsync(K.EditorAll, 9999, "#FF0000");

        Body(result).GetProperty("success").GetBoolean().Should().BeFalse();
        await NothingWrittenAsync();
    }

    // ---- only a custom shift type is coloured ------------------------------------------------------------------------

    [Theory]
    [InlineData(K.StMorningAlhut)]   // MORNING: a built-in, painted by the area palette
    [InlineData(K.StHome)]           // HOME: its seeded colour must stay untouched
    [InlineData(-1)]                 // a Tech seed type (HANAVA), added by the test
    public async Task ABuiltInType_IsRefused_409_AndKeepsItsColumn(int id)
    {
        if (id < 0)
        {
            id = 74;
            AddType(id, ShiftType.TECH_HANAVA, ShiftScope.Molecule, K.Molecule1, areaId: null, companyId: null, jobTypeId: K.Alhut, rowColor: "#4A90D9");
        }
        else
        {
            Paint(id, "#F8E7B1");
        }
        var before = await StoredColourAsync(id);

        var result = await SaveAsync(K.EditorAll, id, "#FF0000");

        Status(result).Should().Be(409);
        Body(result).GetProperty("success").GetBoolean().Should().BeFalse();
        Body(result).GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace();
        (await StoredColourAsync(id)).Should().Be(before, "a built-in type is never coloured, whatever RowColor it carries");
        await NothingWrittenAsync();
    }

    // ---- only a strict #RRGGBB is stored ----------------------------------------------------------------------------

    public static TheoryData<string> InvalidColours() => StoredColorPayloads.InvalidData();

    [Theory]
    [MemberData(nameof(InvalidColours))]
    public async Task AnInvalidColour_IsRefused_400_AndTheColumnIsUnchanged(string payload)
    {
        Paint(K.StCustomAlhut, "#112233");

        var result = await SaveAsync(K.EditorAll, K.StCustomAlhut, payload);

        Status(result).Should().Be(400);
        Body(result).GetProperty("success").GetBoolean().Should().BeFalse();
        (await StoredColourAsync(K.StCustomAlhut)).Should().Be("#112233");
        await NothingWrittenAsync();
    }

    // ---- saving ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Clear_RemovesTheColour_AndTheAuditRowSaysNone()
    {
        Paint(K.StCustomAlhut, "#112233");

        var result = await SaveAsync(K.EditorAll, K.StCustomAlhut, color: "#FF0000", clear: true);

        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        (await StoredColourAsync(K.StCustomAlhut)).Should().BeNull("Clear wins over a colour sent with it");
        var row = (await _kit.AuditRowsAsync()).Should().ContainSingle().Subject;
        row.Action.Should().Be("ShiftTypeColorChanged");
        row.Description.Should().Contain("from #112233 to none");
    }

    [Fact]
    public async Task TheSameColourInAnotherCase_ChangesNothing_AndWritesNoAuditRow()
    {
        Paint(K.StCustomAlhut, "#3B82F6");

        var result = await SaveAsync(K.EditorAll, K.StCustomAlhut, "#3b82f6");

        var body = Body(result);
        body.GetProperty("success").GetBoolean().Should().BeTrue("an unchanged save is not an error");
        body.GetProperty("changed").GetBoolean().Should().BeFalse();
        (await StoredColourAsync(K.StCustomAlhut)).Should().Be("#3B82F6");
        await NothingWrittenAsync();
    }

    [Fact]
    public async Task AChange_StoresTheUpperCaseColour_AndWritesExactlyOneAuditRow()
    {
        Paint(K.StCustomAlhut, "#112233");

        var result = await SaveAsync(K.EditorAll, K.StCustomAlhut, "#ff8800");

        var body = Body(result);
        body.GetProperty("success").GetBoolean().Should().BeTrue();
        body.GetProperty("changed").GetBoolean().Should().BeTrue();
        (await StoredColourAsync(K.StCustomAlhut)).Should().Be("#FF8800");
        var row = (await _kit.AuditRowsAsync()).Should().ContainSingle().Subject;
        row.Action.Should().Be("ShiftTypeColorChanged");
        row.EntityType.Should().Be("ShiftType");
        row.EntityId.Should().Be(K.StCustomAlhut);
        row.Description.Should().Contain("from #112233 to #FF8800").And.Contain(string.Create(CultureInfo.InvariantCulture, $"({K.StCustomAlhut})"));
    }

    [Fact]
    public async Task AMoleculeType_InvalidatesTheMoleculeCache_Once()
    {
        await SaveAsync(K.EditorAll, K.StCustomAlhut, "#FF8800");

        _kit.Cache.Verify(c => c.InvalidateMoleculeCache(K.Molecule1, K.Alhut), Times.Once);
        _kit.Cache.Verify(c => c.InvalidateAreaCache(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
        _kit.Cache.Verify(c => c.InvalidateCache(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task AnAreaType_InvalidatesTheAreaCache_Once()
    {
        AddAreaEditor();
        AddType(75, "CUSTOM_AREA_WIDE", ShiftScope.Area, moleculeId: null, areaId: K.Area1, companyId: null, jobTypeId: K.Alhut);

        var result = await SaveAsync(AreaEditor, 75, "#FF8800");

        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        _kit.Cache.Verify(c => c.InvalidateAreaCache(K.Area1, K.Alhut), Times.Once);
        _kit.Cache.Verify(c => c.InvalidateMoleculeCache(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
    }

    [Fact]
    public async Task ADeskType_InvalidatesTheDeskCache_Once()
    {
        AddType(76, "CUSTOM_DESK_ONLY", ShiftScope.Company, moleculeId: null, areaId: null, companyId: K.DeskA, jobTypeId: K.Alhut);

        var result = await SaveAsync(K.EditorAll, 76, "#FF8800");

        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        _kit.Cache.Verify(c => c.InvalidateCache(K.DeskA), Times.Once);
        _kit.Cache.Verify(c => c.InvalidateMoleculeCache(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
    }

    // ---- a type made on a Schedule Table ----------------------------------------------------------------------------

    [Fact]
    public async Task AScheduleTableType_MadeInMoleculeMode_CanBeColoured()
    {
        // Table.OnPostCreateCustomShiftTypeAsync: key CUSTOM_{8 hex}, the active desk, the molecule, the job type, a name and no name key
        AddType(77, "CUSTOM_3F9A12BC", ShiftScope.Molecule, moleculeId: K.Molecule1, areaId: null, companyId: K.DeskA, jobTypeId: K.Alhut);

        var result = await SaveAsync(K.EditorAll, 77, "#2E7D32");

        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        (await StoredColourAsync(77)).Should().Be("#2E7D32");
    }

    [Fact]
    public void AScheduleTableType_MadeOutsideMoleculeMode_CannotBeStored_SoNoUncolourableOneExists()
    {
        // The plan assumed a type made outside molecule mode (the page posts moleculeId null; Scope keeps its default, Molecule) would be stored
        // with no molecule and then be refused by the edit policy. The database refuses that row first (CK_ShiftType_Molecule_Scope, migration
        // 20260324030331), so there is no such type to colour or to refuse: this pins the fact the documented limit rests on.
        var act = () => AddType(78, "CUSTOM_7C01DE55", ShiftScope.Molecule, moleculeId: null, areaId: null, companyId: K.DeskA, jobTypeId: K.Alhut);

        var failure = act.Should().Throw<DbUpdateException>().Which;
        failure.InnerException!.Message.Should().Contain("CK_ShiftType_Molecule_Scope");
    }
}
