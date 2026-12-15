using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.ShiftAssignScopeWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-37 (Q36 = A): the legacy <c>/Calendar/Table</c> page renamed and re-timed a shift type for anyone who could ASSIGN on it - a
/// weaker right than the Blueprints page asks (EditShiftTypes). A user the Blueprints page treats as read-only could change a
/// shift type's name and times through the legacy handler. Now the handler asks the same <see cref="IShiftTypeEditPolicy"/> after
/// its assign check, and audits what changed as ShiftTypeRenamed / ShiftTypeRetimed (the Blueprints actions) instead of the old
/// ShiftMetadataUpdated. Real SQLite, real grant service, the page built by the app's DI (ShiftAssignScopeWorld).
/// </summary>
public sealed class TableShiftMetadataAuthorizationTests : IDisposable
{
    private readonly W _world = W.Create();

    public void Dispose() => _world.Dispose();

    /// <summary>Adds an EditShiftTypes grant (the world seeds the assign / view / admin grant types only).</summary>
    private void GrantEdit(int userId, int? areaId = null, int? moleculeId = null, int? jobTypeId = null)
    {
        var type = GrantTypeSeed.GetGrantTypes().Single(g => g.Key == "EditShiftTypes");
        if (!_world.Db.GrantTypes.Any(g => g.Id == type.Id))
            _world.Db.GrantTypes.Add(type);
        _world.Db.Grants.Add(new Grant
        {
            UserId = userId,
            GrantTypeId = type.Id,
            AreaId = areaId,
            MoleculeId = moleculeId,
            JobTypeId = jobTypeId,
            CanOwn = true
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private static TableModel.UpdateShiftMetadataRequest Request(int shiftTypeId, string name = "Late", string start = "10:00", string end = "18:00")
        => new() { ShiftTypeId = shiftTypeId, Name = name, StartTime = start, EndTime = end };

    private async Task<ShiftType> RowAsync(int shiftTypeId)
        => await _world.Db.ShiftTypes.AsNoTracking().SingleAsync(s => s.Id == shiftTypeId);

    private static Mock<IAuditLogService> AuditOf(W.RequestScope scope)
        => Mock.Get(scope.Services.GetRequiredService<IAuditLogService>());

    private static void VerifyNoAudit(W.RequestScope scope)
        => AuditOf(scope).Verify(a => a.LogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()),
            Times.Never);

    private static void VerifyAudited(W.RequestScope scope, string action, int shiftTypeId, params string[] descriptionParts)
        => AuditOf(scope).Verify(a => a.LogAsync(action, "ShiftType", shiftTypeId,
                It.Is<string>(d => descriptionParts.All(d.Contains)), It.IsAny<string?>()),
            Times.Once, $"one {action} audit row for shift type {shiftTypeId} mentioning {string.Join(" / ", descriptionParts)}");

    // ---- refusals ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnAssignGrantHolder_WithoutTheBlueprintsEditRight_IsRefused_RowAndAuditUntouched()
    {
        var before = await RowAsync(W.StM1);
        using var scope = _world.As(W.M1Admin);

        var result = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM1));

        W.StatusOf(result).Should().Be(403);
        W.Succeeded(result).Should().BeFalse();
        var after = await RowAsync(W.StM1);
        after.NameEn.Should().Be(before.NameEn, "a refused rename must not touch the row");
        after.Start.Should().Be(before.Start);
        after.End.Should().Be(before.End);
        VerifyNoAudit(scope);
    }

    [Fact]
    public async Task AnEditorWithoutTheAssignGrant_IsStillRefused_BothRightsAreRequired()
    {
        GrantEdit(W.NoGrant, moleculeId: W.Molecule1);
        var before = await RowAsync(W.StM1);
        using var scope = _world.As(W.NoGrant);

        var result = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM1));

        W.StatusOf(result).Should().Be(403);
        (await RowAsync(W.StM1)).NameEn.Should().Be(before.NameEn);
        VerifyNoAudit(scope);
    }

    [Fact]
    public async Task AnEditorOfAnotherJobType_IsRefused_ForTheTextShift_AndAllowedForTheAlhutShift()
    {
        // assign on all of Molecule 1, edit right only for the Alhut job type
        GrantEdit(W.M1Admin, moleculeId: W.Molecule1, jobTypeId: W.Alhut);
        var textBefore = await RowAsync(W.StM1Text);

        using (var scope = _world.As(W.M1Admin))
        {
            var refused = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM1Text));

            W.StatusOf(refused).Should().Be(403);
            W.BodyOf(refused).GetProperty("error").GetString().Should().Contain("Text",
                "the refusal names the job type, exactly as the Blueprints page does");
            (await RowAsync(W.StM1Text)).NameEn.Should().Be(textBefore.NameEn);
            VerifyNoAudit(scope);
        }

        using (var scope = _world.As(W.M1Admin))
        {
            var allowed = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM1));

            W.Succeeded(allowed).Should().BeTrue();
            (await RowAsync(W.StM1)).NameEn.Should().Be("Late");
        }
    }

    // ---- what the editor gets ---------------------------------------------------------------------------------------

    [Fact]
    public async Task AnEditorOfTheScope_IsApplied_AndAuditedAsRenamedAndRetimed()
    {
        GrantEdit(W.AreaAdmin, areaId: W.Area1);
        using var scope = _world.As(W.AreaAdmin);

        var result = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM1));

        W.Succeeded(result).Should().BeTrue();
        var after = await RowAsync(W.StM1);
        after.NameEn.Should().Be("Late");
        after.Start.Should().Be(new TimeOnly(10, 0));
        after.End.Should().Be(new TimeOnly(18, 0));
        VerifyAudited(scope, "ShiftTypeRenamed", W.StM1, "P009_M1", "Late");
        VerifyAudited(scope, "ShiftTypeRetimed", W.StM1, "P009_M1", "08:00-16:00", "10:00-18:00");
        AuditOf(scope).Verify(a => a.LogAsync("ShiftMetadataUpdated", It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()),
            Times.Never, "the generic action is replaced by the two Blueprints actions");
    }

    [Fact]
    public async Task OnlyTheNameChanged_AuditsOnlyTheRename()
    {
        GrantEdit(W.AreaAdmin, areaId: W.Area1);
        using var scope = _world.As(W.AreaAdmin);

        var result = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM1, name: "Late", start: "08:00", end: "16:00"));

        W.Succeeded(result).Should().BeTrue();
        VerifyAudited(scope, "ShiftTypeRenamed", W.StM1, "Late");
        AuditOf(scope).Verify(a => a.LogAsync("ShiftTypeRetimed", It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()),
            Times.Never);
    }

    [Fact]
    public async Task OnlyTheTimesChanged_AuditsOnlyTheRetime()
    {
        GrantEdit(W.AreaAdmin, areaId: W.Area1);
        using var scope = _world.As(W.AreaAdmin);

        var result = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM1, name: "P009_M1", start: "09:00", end: "17:00"));

        W.Succeeded(result).Should().BeTrue();
        VerifyAudited(scope, "ShiftTypeRetimed", W.StM1, "08:00-16:00", "09:00-17:00");
        AuditOf(scope).Verify(a => a.LogAsync("ShiftTypeRenamed", It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>()),
            Times.Never);
    }

    [Fact]
    public async Task NothingChanged_IsASuccess_WithoutAnAuditRow()
    {
        GrantEdit(W.AreaAdmin, areaId: W.Area1);
        using var scope = _world.As(W.AreaAdmin);

        var result = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM1, name: "P009_M1", start: "08:00", end: "16:00"));

        W.Succeeded(result).Should().BeTrue();
        VerifyNoAudit(scope);
    }

    // ---- the two pages agree ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.M1Admin, false)]
    [InlineData(W.AreaAdmin, true)]
    public async Task TheTablePage_AndTheBlueprintsPolicy_GiveTheSameAnswer(int userId, bool withEditRight)
    {
        if (withEditRight)
            GrantEdit(userId, areaId: W.Area1);
        using var scope = _world.As(userId);
        var policy = new ShiftTypeEditPolicy(scope.Services.GetRequiredService<IGrantService>(), scope.Db, scope.Services.GetRequiredService<ITenantResolver>());
        var shiftType = await RowAsync(W.StM1);

        var blueprintsAllows = (await policy.CanEditAsync(userId, shiftType)).Allowed;
        var tableResult = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM1));

        blueprintsAllows.Should().Be(withEditRight);
        W.Succeeded(tableResult).Should().Be(blueprintsAllows, "the legacy page must not allow what the Blueprints page forbids");
    }

    // ---- another molecule's shift type (M-3) ------------------------------------------------------------------------

    [Fact]
    public async Task AnEditorOfMolecule1_CannotRenameOrRetimeAMolecule2Type_RowAndAuditUntouched()
    {
        GrantEdit(W.M1Admin, moleculeId: W.Molecule1);
        var before = await RowAsync(W.StM2);
        using var scope = _world.As(W.M1Admin);

        var result = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(W.StM2));

        W.StatusOf(result).Should().Be(403);
        var after = await RowAsync(W.StM2);
        after.NameEn.Should().Be(before.NameEn);
        after.Start.Should().Be(before.Start);
        after.End.Should().Be(before.End);
        VerifyNoAudit(scope);
    }

    // ---- the Edit button follows the rights (M-2) --------------------------------------------------------------------

    private async Task<List<ShiftType>> MoleculeOneTypesAsync()
        => await _world.Db.ShiftTypes.AsNoTracking()
            .Where(s => s.Id == W.StM1 || s.Id == W.StM1Text || s.Id == W.StM1Shared || s.Id == W.StM2)
            .OrderBy(s => s.Id).ToListAsync();

    [Fact]
    public async Task TheEditButton_IsOfferedOnlyForTheTypesTheViewerMayRename()
    {
        // assign on every job type of Molecule 1, but the edit right for the Alhut job type only
        GrantEdit(W.M1Admin, moleculeId: W.Molecule1, jobTypeId: W.Alhut);
        using var scope = _world.As(W.M1Admin);

        var editable = await scope.Table().ResolveEditableShiftTypeIdsAsync(await MoleculeOneTypesAsync());

        editable.Should().BeEquivalentTo(new[] { W.StM1, W.StM1Shared },
            "Alhut and the shared type yes; the Text type (job-type step) and Molecule 2's type (no grant there) no");
    }

    [Fact]
    public async Task AViewerWithAssignButWithoutTheEditRight_GetsNoEditButton()
    {
        using var scope = _world.As(W.M1Admin);

        (await scope.Table().ResolveEditableShiftTypeIdsAsync(await MoleculeOneTypesAsync())).Should().BeEmpty();
    }

    [Fact]
    public async Task AnEditorWithoutTheAssignGrant_GetsNoEditButton_BothRightsAreRequired()
    {
        GrantEdit(W.NoGrant, moleculeId: W.Molecule1);
        using var scope = _world.As(W.NoGrant);

        (await scope.Table().ResolveEditableShiftTypeIdsAsync(await MoleculeOneTypesAsync())).Should().BeEmpty();
    }

    [Fact]
    public async Task AnEditorOfTheWholeArea_GetsTheButtonOnEveryTypeInReach()
    {
        GrantEdit(W.AreaAdmin, areaId: W.Area1);
        using var scope = _world.As(W.AreaAdmin);

        var editable = await scope.Table().ResolveEditableShiftTypeIdsAsync(await MoleculeOneTypesAsync());

        editable.Should().BeEquivalentTo(new[] { W.StM1, W.StM1Text, W.StM1Shared, W.StM2 });
    }

    [Fact]
    public async Task TheButtonSet_AndTheHandler_Agree_NoOfferedActionIsRefused_NoHiddenOneAllowed()
    {
        GrantEdit(W.M1Admin, moleculeId: W.Molecule1, jobTypeId: W.Alhut);
        IReadOnlyCollection<int> editable;
        using (var scope = _world.As(W.M1Admin))
            editable = await scope.Table().ResolveEditableShiftTypeIdsAsync(await MoleculeOneTypesAsync());

        foreach (var shiftTypeId in new[] { W.StM1, W.StM1Text, W.StM1Shared, W.StM2 })
        {
            using var scope = _world.As(W.M1Admin);
            var result = await scope.Table().OnPostUpdateShiftMetadataAsync(Request(shiftTypeId));
            W.Succeeded(result).Should().Be(editable.Contains(shiftTypeId), $"shift type {shiftTypeId}");
        }
    }

    [Theory]
    [InlineData("AuditAction_ShiftTypeRenamed")]
    [InlineData("AuditAction_ShiftTypeRetimed")]
    public void TheAuditActionsTheLegacyHandlerWrites_HaveALabel(string key)
        => BlueprintsPageKit.RealLocalizer()[key].ResourceNotFound.Should().BeFalse($"{key} is in the resx (PT-05 added it)");
}
