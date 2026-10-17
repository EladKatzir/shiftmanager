using FluentAssertions;
using ShiftManager.Data.SeedData;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// P0-05: the seed definition of the one global emergency switch of the calendar annotations redesign. It ships
/// DARK during development (QA-03 flips the entry to the enabled helper before the release), is global, and is the
/// only annotation flag there will ever be — a second flag would let desks split.
/// </summary>
public class FeatureFlagSeedAnnotationTests
{
    [Fact]
    public void CalendarAnnotationsFlag_HasTheContractName()
    {
        FeatureFlagSeed.Flags.CalendarAnnotations.Should().Be("FF_CALENDAR_ANNOTATIONS");
    }

    [Fact]
    public void CalendarAnnotationsFlag_IsSeededOnce_AsAGlobalDisabledRow()
    {
        var flag = FeatureFlagSeed.GetFeatureFlags()
            .Where(f => f.Name == FeatureFlagSeed.Flags.CalendarAnnotations)
            .Should().ContainSingle("seeding is keyed by name, and a duplicate would be silently dropped").Subject;

        flag.IsEnabled.Should().BeFalse("the redesign stays dark during development; QA-03 enables it");
        flag.CompanyId.Should().BeNull("the switch is global, never per desk");
        flag.UserId.Should().BeNull("the switch is global, never per user");
        flag.Description.Should().NotBeNullOrWhiteSpace("the Owner Feature Flags page shows the description");
    }

    [Fact]
    public void CalendarAnnotations_IsTheOnlyAnnotationFlag()
    {
        // One cutover for every desk: no per-calendar, per-mode or per-feature annotation flags.
        FeatureFlagSeed.GetFeatureFlags()
            .Where(f => f.Name.Contains("ANNOTATION", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Name)
            .Should().Equal(FeatureFlagSeed.Flags.CalendarAnnotations);
    }
}
