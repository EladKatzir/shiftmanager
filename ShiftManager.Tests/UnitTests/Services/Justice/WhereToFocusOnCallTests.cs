using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.UnitTests.Services.Justice.FairnessTestData;
using static ShiftManager.Tests.UnitTests.Services.Justice.OnCallPoolTestWorld;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// <c>OnCallFairnessBuilder.FocusAsync</c> (plan 4.8, on-call holes): the (date, duty type) pairs of the period with no uncancelled
/// duty by a person of the area, from today on, date first then type value, the first five. Today is Wednesday 2026-12-16.
/// </summary>
public sealed class WhereToFocusOnCallTests : IDisposable
{
    private static readonly DateTime Early = Utc(2026, 11, 25);

    private readonly OnCallPoolTestWorld _world = new();

    public void Dispose()
    {
        _world.Dispose();
        GC.SuppressFinalize(this);
    }

    private OnCallFairnessBuilder Builder() => new(_world.Db, FixedClock.OnLocalDate(Today), names: null, tenantResolver: null);

    private Task<IReadOnlyList<FocusItem>> FocusAsync(int? hostMoleculeId = MoleculeA, FairnessPeriod? period = null)
        => Builder().FocusAsync(Query(FairnessTab.OnCall, period), hostMoleculeId, CancellationToken.None);

    private static (DateOnly Date, int Type) Key(FocusItem item) => (item.Hole.Date, item.Hole.DutyTypeValue!.Value);

    [Fact]
    public async Task ADutyByAPersonOfAnotherArea_DoesNotFillTheHole_ButOneOfThisAreaDoes_AndACancelledOneDoesNot()
    {
        var other = _world.User("Elsewhere", DeskC1);                 // Area 2
        var mine = _world.User("Mine", DeskB1);                       // Area 1 (the second molecule)
        _world.Duty(other, new DateOnly(2026, 12, 16), Early, type: 0);   // another area's duty: the hole stays
        _world.Duty(mine, new DateOnly(2026, 12, 17), Early, type: 0);    // this area's duty: filled
        _world.Duty(mine, new DateOnly(2026, 12, 18), Early, type: 0, canceled: true); // cancelled: the hole stays

        var items = await FocusAsync();

        items.Select(Key).Should().Equal(
            (new DateOnly(2026, 12, 16), 0), (new DateOnly(2026, 12, 16), 1),
            (new DateOnly(2026, 12, 17), 1),
            (new DateOnly(2026, 12, 18), 0), (new DateOnly(2026, 12, 18), 1));
        items.Select(Key).Should().NotContain((new DateOnly(2026, 12, 17), 0), "Hakam on the 17th is covered by a person of the area");
    }

    [Fact]
    public async Task TheHoles_AreOrderedByDateThenTypeValue_AndOnlyTheFirstFiveAreReturned()
    {
        _world.CustomType(2, "Gate", "שער");
        _world.CustomType(9, "Reserve", "מילואים", active: false);

        var items = await FocusAsync();

        items.Should().HaveCount(5);
        items.Select(Key).Should().Equal(
            (new DateOnly(2026, 12, 16), 0), (new DateOnly(2026, 12, 16), 1), (new DateOnly(2026, 12, 16), 2),
            (new DateOnly(2026, 12, 17), 0), (new DateOnly(2026, 12, 17), 1));
    }

    [Fact]
    public async Task TheNames_AreTheDutyTypeNames_ResourceKeyForTheBuiltInsAndHeAndEnForACustomType()
    {
        _world.CustomType(2, "Gate", "שער");

        var items = await FocusAsync();

        items[0].What.Should().Be(new FairnessName("Hakam", null, null));
        items[1].What.Should().Be(new FairnessName("Lead", null, null));
        items[2].What.Should().Be(new FairnessName(null, "Gate", "שער"));
        items[0].Hole.Label.Should().Contain("Hakam").And.NotContain("Type 0", "the English fallback names the duty");
        items[2].Hole.Label.Should().Contain("Gate");
    }

    [Fact]
    public async Task AHostMoleculeOutsideTheViewedAreaOrMissing_GivesNoItems()
    {
        (await FocusAsync(hostMoleculeId: MoleculeC)).Should().BeEmpty("molecule C belongs to another area");
        (await FocusAsync(hostMoleculeId: null)).Should().BeEmpty();
        (await FocusAsync(hostMoleculeId: 999)).Should().BeEmpty("an unknown molecule");
        (await FocusAsync(hostMoleculeId: MoleculeB)).Should().NotBeEmpty("another molecule of the same area is fine");
    }

    [Fact]
    public async Task EachItem_CarriesTheOnDutyHoleFields_TheHostMolecule_AndTheWindowIsTodayThroughTheEndOfThePeriod()
    {
        var items = await FocusAsync();

        var first = items[0];
        first.Hole.Should().Be(new UnfilledHole("onduty", null, new DateOnly(2026, 12, 16), first.Hole.Label, 1, null, null, 0, null));
        items.Should().OnlyContain(i => i.MoleculeId == MoleculeA && i.Hole.Kind == "onduty" && i.Hole.Deficit == 1
            && i.Hole.ShiftInstanceId == null && i.Hole.CompanyId == null && i.Hole.JobTypeId == null && i.Hole.UserId == null);

        // a period that starts after today starts there; one that ends before it has nothing left to fill
        var late = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 12, 29), new DateOnly(2026, 12, 31), false);
        (await FocusAsync(period: late)).Select(Key).Should().Equal(
            (new DateOnly(2026, 12, 29), 0), (new DateOnly(2026, 12, 29), 1),
            (new DateOnly(2026, 12, 30), 0), (new DateOnly(2026, 12, 30), 1),
            (new DateOnly(2026, 12, 31), 0));
        var past = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), false);
        (await FocusAsync(period: past)).Should().BeEmpty();
        var shortWindow = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 16), false);
        (await FocusAsync(period: shortWindow)).Select(Key).Should().Equal((new DateOnly(2026, 12, 16), 0), (new DateOnly(2026, 12, 16), 1));
    }
}
