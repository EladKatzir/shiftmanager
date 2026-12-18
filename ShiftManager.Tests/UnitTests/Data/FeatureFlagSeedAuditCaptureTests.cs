using FluentAssertions;
using ShiftManager.Data.SeedData;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-26 / B2: the seed definition of the global kill switch of the automatic audit capture. It is seeded ON (every desk is captured from the
/// first start), it is global, and seeding inserts only MISSING names, so a row the owner switched OFF is never switched back ON by a re-seed.
/// </summary>
public class FeatureFlagSeedAuditCaptureTests
{
    [Fact]
    public void AuditChangeCapture_IsSeededOnce_AsAGlobalEnabledRow()
    {
        FeatureFlagSeed.Flags.AuditChangeCapture.Should().Be("FF_AUDIT_CHANGE_CAPTURE");

        var flag = FeatureFlagSeed.GetFeatureFlags()
            .Where(f => f.Name == FeatureFlagSeed.Flags.AuditChangeCapture)
            .Should().ContainSingle("seeding is keyed by name, and a duplicate would be silently dropped").Subject;

        flag.IsEnabled.Should().BeTrue("capture is ON from the first start");
        flag.CompanyId.Should().BeNull("the switch is global, never per desk");
        flag.UserId.Should().BeNull("the switch is global, never per user");
        flag.Description.Should().NotBeNullOrWhiteSpace("the Owner Feature Flags page shows the description");
    }

    [Fact]
    public void TheDescription_SaysThatOnlyTheGlobalRowCounts()
    {
        // The Owner Feature Flags page lets a person add a company or user row of any flag; the switch reads the global row only (the same sentence
        // the calendar annotations flag uses).
        var flag = FeatureFlagSeed.GetFeatureFlags().Single(f => f.Name == FeatureFlagSeed.Flags.AuditChangeCapture);

        flag.Description.Should().Contain("company and user override rows are ignored").And.Contain("global row");
    }

    [Fact]
    public async Task AnExistingRowSwitchedOff_StaysOff_AfterAReSeed()
    {
        // Program.cs seeds with "insert the names that are missing" (the H-04 block, :1575-1583). This mirrors that rule against a real database.
        await using var fx = await SqliteDbContextFixture.CreateAsync();
        var db = fx.Db;
        var seeded = FeatureFlagSeed.GetFeatureFlags();
        db.FeatureFlags.AddRange(seeded);
        await db.SaveChangesAsync();
        var row = db.FeatureFlags.Single(f => f.Name == FeatureFlagSeed.Flags.AuditChangeCapture);
        row.IsEnabled = false;
        await db.SaveChangesAsync();

        var existingNames = db.FeatureFlags.Select(f => f.Name).ToHashSet();
        var missing = FeatureFlagSeed.GetFeatureFlags().Where(f => !existingNames.Contains(f.Name)).ToList();
        db.FeatureFlags.AddRange(missing);
        await db.SaveChangesAsync();

        missing.Should().BeEmpty();
        db.FeatureFlags.Count(f => f.Name == FeatureFlagSeed.Flags.AuditChangeCapture).Should().Be(1);
        db.FeatureFlags.Single(f => f.Name == FeatureFlagSeed.Flags.AuditChangeCapture).IsEnabled.Should().BeFalse();
    }
}
