using FluentAssertions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.UnitTests.Services.Justice.FairnessTestData;
using static ShiftManager.Tests.UnitTests.Services.Justice.OnCallPoolTestWorld;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The performance contract of the on-call tab (plan 10.2, W-P): a build sends a FIXED number of SQL commands, at most ten, that does
/// not grow with the number of people or of duty types, and a comparison costs exactly twice as many (two builds, one after the other).
/// The commands are counted on the real SQLite connection by <see cref="AnnotationQueryCounter"/>.
/// </summary>
public sealed class OnCallQueryBudgetTests
{
    private const int Budget = 10;
    private static readonly DateTime Early = Utc(2026, 11, 25);
    private static readonly FairnessAccess Everyone = new(new HashSet<int>(), new HashSet<int>(), AllPeopleVisible: true);

    /// <summary>Seeds a world with <paramref name="people"/> people and <paramref name="customTypes"/> custom duty types, then counts one tab build.</summary>
    private static async Task<int> CountAsync(int people, int customTypes, bool compare)
    {
        var counter = new AnnotationQueryCounter();
        using var world = new OnCallPoolTestWorld(counter);
        var desks = new[] { DeskA1, DeskA2, DeskB1 };
        for (var t = 0; t < customTypes; t++) world.CustomType(2 + t, "Custom " + t, "מותאם " + t);
        for (var i = 0; i < people; i++)
        {
            var person = world.User("Person " + i, desks[i % desks.Length]);
            world.Duty(person, new DateOnly(2026, 12, 2 + i % 10), Early);                    // done
            world.Duty(person, new DateOnly(2026, 12, 20 + i % 10), Early);                   // planned
            if (customTypes > 0) world.Duty(person, new DateOnly(2026, 12, 5), Early, type: 2 + i % customTypes);
            if (i % 5 == 0) world.Pool(person, 0, OnCallPoolMode.Off, Utc(2026, 12, 6));      // switched off
            if (i % 7 == 0) world.Pool(person, 1, OnCallPoolMode.On, Early);                  // ticked on
        }
        var clock = FixedClock.OnLocalDate(Today);
        var q = compare
            ? Query(FairnessTab.OnCall, compare: new FairnessCompare(FairnessCompareKind.Custom, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false))
            : Query(FairnessTab.OnCall);
        counter.Reset();

        FairnessView view;
        if (compare)
        {
            var service = new JusticeService(world.Db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(),
                Mock.Of<IOnDutyService>(), clock);
            view = await service.GetFairnessViewAsync(q, Everyone, CancellationToken.None);
        }
        else
        {
            view = await new OnCallFairnessBuilder(world.Db, clock, names: null, tenantResolver: null).BuildAsync(q, Everyone, CancellationToken.None);
        }

        view.Tables.Should().HaveCount(2 + customTypes, "the seeded world really was built, so the count is not of an empty view");
        view.Tables[0].Rows.Should().NotBeEmpty();
        return counter.Commands.Count;
    }

    [Fact]
    public async Task ABuild_SendsTheSameFewCommands_ForSixAndSixtyPeople_AndAComparisonExactlyDoubles()
    {
        var six = await CountAsync(people: 6, customTypes: 2, compare: false);
        var sixty = await CountAsync(people: 60, customTypes: 2, compare: false);
        var sixtyCompared = await CountAsync(people: 60, customTypes: 2, compare: true);

        sixty.Should().Be(six, "the number of commands must not grow with the number of people");
        sixty.Should().BeInRange(1, Budget);
        sixtyCompared.Should().Be(2 * sixty, "a comparison is exactly two builds");
    }

    [Fact]
    public async Task ABuild_SendsTheSameFewCommands_ForTwoAndSixDutyTypes()
    {
        var two = await CountAsync(people: 12, customTypes: 0, compare: false);
        var six = await CountAsync(people: 12, customTypes: 4, compare: false);

        six.Should().Be(two, "the number of commands must not grow with the number of duty types");
        six.Should().BeInRange(1, Budget);
    }
}
