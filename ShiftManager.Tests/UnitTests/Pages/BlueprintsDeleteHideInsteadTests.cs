using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Owner;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-07 / Q8 = A: a refused shift-type delete offers "Hide from my calendar" instead - but only when the switch is on (with it off
/// the toggle does not exist, so the text must not point at it). The pointer is ONE separate localized sentence appended to every
/// refusal (system type, in use, staged in a draft, capacity override); a deletable type's confirmation does not carry it.
/// Real SQLite with foreign keys on, the page on desk A.
/// </summary>
public sealed class BlueprintsDeleteHideInsteadTests : IDisposable
{
    private readonly K _kit = K.Create();

    public void Dispose() => _kit.Dispose();

    private BlueprintsModel Page(bool switchOn) => _kit.Model(K.EditorAll, K.DeskA, p => p.WithDeskHide(switchOn));

    private static string Msg(string key, params object[] args) => K.RealLocalizer()[key, args].Value;

    private static string? Error(BlueprintsModel model) => model.TempData["ErrorMessage"] as string;

    private static string Pointer => Msg("Blueprints_DeleteHideInstead");

    private static JsonElement Body(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        return doc.RootElement.Clone();
    }

    public static TheoryData<string> Refusals => new() { "system", "in-use", "draft", "capacity" };

    /// <summary>Arranges <paramref name="refusal"/> and returns (shift type id, the refusal text WITHOUT any pointer).</summary>
    private (int ShiftTypeId, string Text) Arrange(string refusal)
    {
        switch (refusal)
        {
            case "system":
                return (K.StHome, Msg("Blueprints_DeleteRefused_System", "Home"));
            case "in-use":
                _kit.AddInstance(K.StMorningAlhut, K.DeskA, (K.Assignee, K.DeskB));
                return (K.StMorningAlhut, Msg("Blueprints_DeleteRefused_InUse", "Morning", 1, 2, 0));
            case "draft":
                _kit.AddDraftCell(K.StCustomAlhut);
                return (K.StCustomAlhut, Msg("Blueprints_DeleteRefused_StagedInDraft", "Extra", 1));
            case "capacity":
                _kit.AddCapacityOverride(K.StCustomAlhut);
                return (K.StCustomAlhut, Msg("Blueprints_DeleteRefused_CapacityOverride", "Extra", 1));
            default:
                throw new ArgumentOutOfRangeException(nameof(refusal));
        }
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task SwitchOn_TheRefusal_PointsAtHideFromMyCalendar(string refusal)
    {
        var (id, text) = Arrange(refusal);
        var model = Page(switchOn: true);

        await model.OnPostDeleteShiftTypeAsync(id, confirmed: true);

        Error(model).Should().Be(text + " " + Pointer);
        Pointer.Should().Contain("Hide from my calendar");
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task SwitchOn_TheUsageCheck_CarriesTheSameRefusalWithThePointer(string refusal)
    {
        var (id, text) = Arrange(refusal);

        var result = await Page(switchOn: true).OnGetCheckShiftTypeUsageAsync(id);

        Body(result).GetProperty("refusal").GetString().Should().Be(text + " " + Pointer);
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task SwitchOff_TheRefusal_IsExactlyTodaysText_NoPointer(string refusal)
    {
        var (id, text) = Arrange(refusal);
        var model = Page(switchOn: false);

        await model.OnPostDeleteShiftTypeAsync(id, confirmed: true);

        Error(model).Should().Be(text);
        var check = await Page(switchOn: false).OnGetCheckShiftTypeUsageAsync(id);
        Body(check).GetProperty("refusal").GetString().Should().Be(text).And.NotContain("Hide from my calendar");
    }

    [Fact]
    public async Task NotWired_TheRefusal_HasNoPointer()
    {
        var (id, text) = Arrange("in-use");
        var model = _kit.Model(K.EditorAll, K.DeskA);

        await model.OnPostDeleteShiftTypeAsync(id, confirmed: true);

        Error(model).Should().Be(text);
    }

    [Fact]
    public async Task SwitchOn_ADeletableTypesConfirmation_DoesNotCarryThePointer()
    {
        _kit.AddInstance(K.StCustomAlhut, K.DeskB, (null, K.DeskB)); // an empty instance: deletable after the confirmation
        var model = Page(switchOn: true);

        var check = await model.OnGetCheckShiftTypeUsageAsync(K.StCustomAlhut);

        Body(check).GetProperty("canDelete").GetBoolean().Should().BeTrue();
        Body(check).GetProperty("warning").GetString().Should().NotContain("Hide from my calendar");
    }

    [Fact]
    public void ThePointer_IsLocalizedInHebrew_WithTheDeskVocabulary()
    {
        K.UseCulture("he-IL");

        Pointer.Should().Contain("הסתר מהלוח שלי").And.NotContain("חברה");
    }
}
