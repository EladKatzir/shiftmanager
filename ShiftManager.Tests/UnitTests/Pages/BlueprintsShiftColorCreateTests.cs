using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11, batch A1 (A.3.2, "Create"): the colour of a new shift type, set in Blueprints at creation by whoever may create it
/// (<c>CreateShiftTypes</c> plus the scope check the handler already makes). It is stored through the strict <c>#RRGGBB</c> sanitiser,
/// upper-cased, in the existing <c>ShiftType.RowColor</c> (no migration). A new type is uncoloured unless the user opts in
/// ("No color" is ticked by default), and an invalid value never stops the type from being created: it becomes "no colour".
/// Real SQLite and the real audit service (<see cref="BlueprintsPageKit"/>).
/// </summary>
public sealed class BlueprintsShiftColorCreateTests : IDisposable
{
    private readonly K _kit = K.Create();

    public void Dispose() => _kit.Dispose();

    private BlueprintsModel Page(int userId = K.EditorAll, string? color = "#3b82f6", bool noColor = false)
    {
        var model = _kit.Model(userId);
        model.NewShiftNameEn = "Late";
        model.NewShiftNameHe = "מאוחר";
        model.NewShiftScope = ShiftScope.Molecule;
        model.NewShiftMoleculeId = K.Molecule1;
        model.NewShiftJobTypeId = K.Alhut;
        model.NewShiftColor = color;
        model.NewShiftNoColor = noColor;
        return model;
    }

    private async Task<ShiftType?> CreatedAsync()
    {
        _kit.Db.ChangeTracker.Clear();
        return await _kit.Db.ShiftTypes.AsNoTracking().SingleOrDefaultAsync(st => st.NameEn == "Late");
    }

    [Fact]
    public async Task AValidColour_IsStoredUpperCase()
    {
        await Page(color: "#3b82f6").OnPostCreateShiftTypeAsync();

        var created = await CreatedAsync();
        created.Should().NotBeNull();
        created!.RowColor.Should().Be("#3B82F6");
        created.Key.Should().StartWith("CUSTOM_", "a type made in Blueprints is a custom type, the only kind that can be coloured");
    }

    [Fact]
    public async Task NoColourTicked_StoresNothing_EvenWhenAColourIsPosted_AndIsTheDefault()
    {
        _kit.Model(K.EditorAll).NewShiftNoColor.Should().BeTrue("a new shift type is uncoloured unless the user opts in");

        await Page(color: "#3B82F6", noColor: true).OnPostCreateShiftTypeAsync();

        var created = await CreatedAsync();
        created.Should().NotBeNull("the type is still created");
        created!.RowColor.Should().BeNull();
    }

    public static TheoryData<string> InvalidColours() => StoredColorPayloads.InvalidData();

    [Theory]
    [MemberData(nameof(InvalidColours))]
    public async Task AnInvalidColour_BecomesNoColour_AndTheTypeIsStillCreated(string payload)
    {
        await Page(color: payload).OnPostCreateShiftTypeAsync();

        var created = await CreatedAsync();
        created.Should().NotBeNull("an invalid colour must not stop the type from being created");
        created!.RowColor.Should().BeNull("only a strict #RRGGBB is ever stored");
        (await _kit.AuditRowsAsync()).Should().ContainSingle().Which.Description.Should().NotContain(StoredColorPayloads.Marker, "the payload is not echoed into the log");
    }

    [Fact]
    public async Task TheCreatedAuditRow_NamesTheColour()
    {
        await Page(color: "#3b82f6").OnPostCreateShiftTypeAsync();

        var row = (await _kit.AuditRowsAsync()).Should().ContainSingle().Subject;
        row.Action.Should().Be("ShiftTypeCreated");
        row.Description.Should().Contain("colour #3B82F6");
    }

    [Fact]
    public async Task TheCreatedAuditRow_SaysNone_WhenThereIsNoColour()
    {
        await Page(noColor: true).OnPostCreateShiftTypeAsync();

        var row = (await _kit.AuditRowsAsync()).Should().ContainSingle().Subject;
        row.Action.Should().Be("ShiftTypeCreated");
        row.Description.Should().Contain("colour none");
    }

    [Fact]
    public async Task WithoutCreateShiftTypes_NothingIsStored_AndNoAuditRowIsWritten()
    {
        await Page(userId: K.NoEdit, color: "#3B82F6").OnPostCreateShiftTypeAsync();

        (await CreatedAsync()).Should().BeNull("a refused create stores nothing, coloured or not");
        (await _kit.AuditRowsAsync()).Should().BeEmpty();
    }
}
