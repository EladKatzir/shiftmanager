using FluentAssertions;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.Helpers.AuditCaptureKit;

namespace ShiftManager.Tests.UnitTests.Services.Audit;

/// <summary>
/// PT-26 / B2: what the automatic capture never writes. Secrets are never stored, free text a person writes is "changed-only" (the row says THAT
/// it changed), a property the catalog does not know is treated as changed-only (fail-closed), and the checked-in inventory of every property of
/// the 45 types agrees with the EF model, so a new property cannot slip in unclassified.
/// </summary>
public sealed class AuditCaptureCatalogRedactionTests
{
    private const string Sentinel = "SENTINEL-secret-text-7f3a";

    // ----- AppUser: secrets and sign-in counters never make a row ------------------------------------------------------------

    [Fact]
    public void AppUser_OnlyPasswordHashSaltAndFailedLoginAttempts_WritesNoRow()
    {
        using var ctx = ModelOnlyContext();
        var u = Attach<AppUser>(ctx, x => { x.Id = EntityId; x.CompanyId = Desk; x.PasswordHash = new byte[] { 1 }; x.PasswordSalt = new byte[] { 2 }; });
        u.PasswordHash = System.Text.Encoding.UTF8.GetBytes(Sentinel);
        u.PasswordSalt = new byte[] { 9, 9 };
        u.FailedLoginAttempts = 3;
        u.LastLoginAttempt = DateTime.UtcNow;

        Rows(ctx).Should().BeEmpty();
    }

    [Fact]
    public void AppUser_DisplayNameAndPasswordHash_RecordsOnlyTheDisplayName()
    {
        using var ctx = ModelOnlyContext();
        var u = Attach<AppUser>(ctx, x => { x.Id = EntityId; x.CompanyId = Desk; x.DisplayName = "Old"; x.PasswordHash = new byte[] { 1 }; });
        u.DisplayName = "New";
        u.PasswordHash = System.Text.Encoding.UTF8.GetBytes(Sentinel);

        var row = Rows(ctx).Single();

        Model(row).Changed.Should().Equal("DisplayName");
        AllText(row).Should().NotContain(Sentinel).And.NotContain("PasswordHash");
    }

    // ----- the name rules --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ApiToken")]
    [InlineData("RefreshToken")]
    [InlineData("Token")]
    [InlineData("PasswordHash")]
    [InlineData("PasswordSalt")]
    [InlineData("ClientSecret")]
    [InlineData("EncryptedApiKey")]
    [InlineData("KeyHash")]
    [InlineData("PlainTextKey")]
    [InlineData("SecurityStamp")]
    [InlineData("LegacyPassword")]
    public void ASecretLookingName_OnASyntheticCatalogType_IsRedacted_EvenIfTheFileSaysRecorded(string property)
    {
        var inventory = new Dictionary<string, AuditPropertyClass> { [$"Widget.{property}"] = AuditPropertyClass.Recorded };

        AuditCaptureCatalog.Classify("Widget", property, false, out _, inventory).Should().Be(AuditPropertyClass.Redacted);
        AuditCaptureCatalog.Classify("Widget", property, false, out _, new Dictionary<string, AuditPropertyClass>())
            .Should().Be(AuditPropertyClass.Redacted, "the name decides even when the file does not list the property");
    }

    [Theory]
    [InlineData("Key")]
    [InlineData("NameKey")]
    [InlineData("ApproverGrantKey")]
    [InlineData("SecondApproverGrantKey")]
    public void APlainKeySuffix_IsNotASecret(string property)
    {
        var inventory = new Dictionary<string, AuditPropertyClass> { [$"Widget.{property}"] = AuditPropertyClass.Recorded };

        AuditCaptureCatalog.Classify("Widget", property, false, out _, inventory).Should().Be(AuditPropertyClass.Recorded);
    }

    [Fact]
    public void ARedactedPropertyIsWrittenAsTheChangedMarker_OnBothSides_NeverTheValue()
    {
        // No catalog type has a redacted property today (AppUser's secrets are ignored altogether), so the writer is exercised through the details
        // writer the engine uses: a redacted value reaches it already as the marker.
        var json = AuditChangeDetails.Build("Modified", new[] { "ApiToken" },
            new Dictionary<string, object?> { ["ApiToken"] = AuditChangeDetails.ChangedValue },
            new Dictionary<string, object?> { ["ApiToken"] = AuditChangeDetails.ChangedValue });

        json.Should().Contain("\\u003Cchanged\\u003E").And.NotContain(Sentinel);
    }

    [Fact]
    public void EverySecretPatternPropertyOfEveryCatalogType_IsRedactedOrIgnored_NeverRecorded()
    {
        using var ctx = ModelOnlyContext();

        foreach (var (key, token) in AuditInventoryCheck.ModelProperties(ctx))
        {
            var type = key[..key.IndexOf('.')];
            var name = key[(key.IndexOf('.') + 1)..];
            if (!AuditCaptureCatalog.IsSecretName(name))
                continue;
            AuditCaptureCatalog.Classify(type, name, token, out _)
                .Should().BeOneOf(new[] { AuditPropertyClass.Redacted, AuditPropertyClass.Ignored }, $"{key} looks like a secret");
        }
    }

    // ----- changed-only text -----------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> ChangedOnlyProperties
        => AuditCaptureCatalog.Inventory.Where(kv => kv.Value == AuditPropertyClass.ChangedOnly).OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new object[] { kv.Key });

    [Fact]
    public void TheChangedOnlyList_IsExactlyTheEightKnownFreeTextProperties_ForARestrictedReader()
    {
        // The audience test: free text written for a RESTRICTED reader (a reason to an approver, a message or e-mail body, a private note, admin-only
        // text) is changed-only; a label or annotation already shown to everyone who sees that page stays recorded (ShiftAssignment.Note,
        // Chore.Notes, OnDuty.Notes).
        AuditCaptureCatalog.Inventory.Where(kv => kv.Value == AuditPropertyClass.ChangedOnly).Select(kv => kv.Key).Should().BeEquivalentTo(
            "Announcement.Content", "Company.SettingsJson", "EmailTemplateCustomization.CustomMessage", "Grant.Notes",
            "SwapRequest.DeclineReason", "SwapRequest.Reason", "TimeOffRequest.Label", "TimeOffRequest.Reason");
    }

    [Theory]
    [InlineData("ShiftAssignment.Note")]
    [InlineData("Chore.Notes")]
    [InlineData("OnDuty.Notes")]
    public void ANoteEveryoneOnThePageSees_StaysRecorded(string key)
    {
        AuditCaptureCatalog.Inventory[key].Should().Be(AuditPropertyClass.Recorded, "the note is shown to everyone who sees that calendar or list");
    }

    [Theory]
    [MemberData(nameof(ChangedOnlyProperties))]
    public void AChangedOnlyProperty_SaysThatItChanged_AndTheTextAppearsInNoColumn(string key)
    {
        var (typeName, property) = (key[..key.IndexOf('.')], key[(key.IndexOf('.') + 1)..]);
        var rule = AuditCaptureCatalog.Rules.Single(r => r.ClrType.Name == typeName);
        using var ctx = ModelOnlyContext();
        var entity = Activator.CreateInstance(rule.ClrType)!;
        rule.ClrType.GetProperty("Id")!.SetValue(entity, EntityId);
        rule.ClrType.GetProperty("CompanyId")?.SetValue(entity, Desk);
        rule.ClrType.GetProperty("UserId")?.SetValue(entity, UserId);
        rule.ClrType.GetProperty(property)!.SetValue(entity, "old " + Sentinel);
        ctx.Attach(entity);
        ctx.Entry(entity).Property(property).CurrentValue = "new " + Sentinel;

        var row = Rows(ctx).Single();

        var model = Model(row);
        model.Changed.Should().Equal(property);
        model.Before[property].GetString().Should().Be("<changed>");
        model.After[property].GetString().Should().Be("<changed>");
        AllText(row).Should().NotContain("SENTINEL");
    }

    [Fact]
    public void AnAddedAnnouncement_RecordsTheTitle_NotTheContent()
    {
        using var ctx = ModelOnlyContext();
        ctx.Add(new Announcement { Id = EntityId, CompanyId = Desk, Title = "Fire drill", Content = Sentinel });

        var row = Rows(ctx).Single();

        var model = Model(row);
        model.After["Title"].GetString().Should().Be("Fire drill");
        model.After["Content"].GetString().Should().Be("<changed>");
        AllText(row).Should().NotContain(Sentinel);
    }

    // ----- private leave ---------------------------------------------------------------------------------------------------------

    private static TimeOffRequest PrivateLeave(AppDbContext ctx, bool isPrivate = true)
        => Attach<TimeOffRequest>(ctx, x =>
        {
            x.Id = EntityId; x.UserId = UserId; x.CompanyId = Desk; x.Private = isPrivate;
            x.StartDate = new DateOnly(2026, 12, 20); x.EndDate = new DateOnly(2026, 12, 22);
            x.Reason = "surgery " + Sentinel; x.Label = "clinic";
        });

    [Fact]
    public void PrivateLeave_StatusChange_LogsOnlyTheStatus()
    {
        using var ctx = ModelOnlyContext();
        var leave = PrivateLeave(ctx);
        leave.Status = RequestStatus.Approved;
        leave.StartDate = new DateOnly(2026, 12, 21);
        leave.Reason = "changed " + Sentinel;

        var row = Rows(ctx).Single();

        var model = Model(row);
        model.Changed.Should().Equal("Status");
        model.Before.Keys.Should().Equal("Status");
        model.After.Keys.Should().Equal("Status");
        AllText(row).Should().NotContain("SENTINEL").And.NotContain("2026-12");
    }

    [Fact]
    public void PrivateLeave_DatesOrReasonOnly_WritesNoRow()
    {
        using var ctx = ModelOnlyContext();
        var leave = PrivateLeave(ctx);
        leave.StartDate = new DateOnly(2026, 12, 21);
        leave.EndDate = new DateOnly(2026, 12, 23);
        leave.Reason = "other";

        Rows(ctx).Should().BeEmpty();
    }

    [Fact]
    public void PrivateLeave_Added_And_Deleted_HoldOnlyTheStatus()
    {
        using var ctx = ModelOnlyContext();
        ctx.Add(new TimeOffRequest { Id = 50, UserId = UserId, CompanyId = Desk, Private = true, StartDate = new DateOnly(2026, 12, 20), EndDate = new DateOnly(2026, 12, 20), Reason = Sentinel });
        var gone = PrivateLeave(ctx);
        ctx.Remove(gone);

        var rows = Rows(ctx).OrderBy(r => r.EntityId).ToList();

        rows.Should().HaveCount(2);
        Model(rows[1]).After.Keys.Should().Equal("Status");   // 50 (added)
        Model(rows[0]).Before.Keys.Should().Equal("Status");  // 41 (deleted)
        rows.Select(AllText).Should().AllSatisfy(t => t.Should().NotContain("SENTINEL").And.NotContain("2026-12"));
    }

    [Fact]
    public void PublicLeave_DatesAreRecorded_ButTheReasonAndLabelAreNot()
    {
        using var ctx = ModelOnlyContext();
        var leave = PrivateLeave(ctx, isPrivate: false);
        leave.StartDate = new DateOnly(2026, 12, 21);
        leave.Reason = "changed " + Sentinel;
        leave.Label = "other label";

        var row = Rows(ctx).Single();

        var model = Model(row);
        model.Changed.Should().Equal("Label", "Reason", "StartDate");
        model.After["StartDate"].GetString().Should().Be("2026-12-21");
        model.After["Reason"].GetString().Should().Be("<changed>");
        model.After["Label"].GetString().Should().Be("<changed>");
        AllText(row).Should().NotContain("SENTINEL");
    }

    [Fact]
    public void ALeaveThatBecomesPrivate_LogsOnlyItsStatusChange()
    {
        using var ctx = ModelOnlyContext();
        var leave = PrivateLeave(ctx, isPrivate: false);
        leave.Private = true;
        leave.Status = RequestStatus.Declined;
        leave.EndDate = new DateOnly(2026, 12, 30);

        Model(Rows(ctx).Single()).Changed.Should().Equal("Status");
    }

    // ----- fail-closed and the frozen inventory ---------------------------------------------------------------------------------

    [Fact]
    public void APropertyTheInventoryDoesNotList_IsChangedOnly_AndIsFlaggedUnlisted()
    {
        var cls = AuditCaptureCatalog.Classify("Widget", "Passphrase", false, out var unlisted, new Dictionary<string, AuditPropertyClass>());

        cls.Should().Be(AuditPropertyClass.ChangedOnly, "an unknown name such as Passphrase must never be recorded");
        unlisted.Should().BeTrue();
    }

    [Theory]
    [InlineData("CreatedAt", false)]
    [InlineData("UpdatedAt", false)]
    [InlineData("RowVersion", false)]
    [InlineData("Concurrency", true)]
    public void BookkeepingAndConcurrencyTokens_AreIgnored_WhateverTheFileSays(string property, bool token)
    {
        var inventory = new Dictionary<string, AuditPropertyClass> { [$"Widget.{property}"] = AuditPropertyClass.Recorded };

        AuditCaptureCatalog.Classify("Widget", property, token, out var unlisted, inventory).Should().Be(AuditPropertyClass.Ignored);
        unlisted.Should().BeFalse();
    }

    [Fact]
    public void TheInventoryFile_ListsEveryEfPropertyOfTheFortyFiveTypes_AndAgreesWithTheRules()
    {
        using var ctx = ModelOnlyContext();
        var path = AuditInventoryCheck.RepositoryFilePath();

        var message = AuditInventoryCheck.Compare(AuditCaptureCatalog.Inventory, AuditInventoryCheck.ModelProperties(ctx), path);

        message.Should().BeNull(message);
    }

    [Fact]
    public void TheEmbeddedInventory_IsTheCheckedInFile()
    {
        static string Norm(string s) => s.Replace("\r\n", "\n");

        Norm(AuditCaptureCatalog.LoadInventoryText()).Should().Be(Norm(File.ReadAllText(AuditInventoryCheck.RepositoryFilePath())));
    }

    [Fact]
    public void TheInventoryMismatchMessage_NamesTheFile_TheMissingLines_TheStaleLines_AndTheRule()
    {
        using var ctx = ModelOnlyContext();
        var doctored = AuditCaptureCatalog.Inventory.ToDictionary(kv => kv.Key, kv => kv.Value);
        doctored.Remove("ShiftAssignment.Note");
        doctored.Remove("AppUser.PasswordHash");
        doctored["Widget.Gone"] = AuditPropertyClass.Recorded;
        doctored["ShiftAssignment.CreatedAt"] = AuditPropertyClass.Recorded;   // disagrees: a stamp is bookkeeping, always ignored

        var message = AuditInventoryCheck.Compare(doctored, AuditInventoryCheck.ModelProperties(ctx), @"C:\repo\Services\Audit\AuditCaptureInventory.txt");

        message.Should().NotBeNull();
        message.Should().Contain(@"C:\repo\Services\Audit\AuditCaptureInventory.txt");
        message.Should().Contain("ADD these lines");
        message.Should().Contain("  AppUser.PasswordHash: redacted").And.Contain("  ShiftAssignment.Note: changed-only");
        message!.IndexOf("AppUser.PasswordHash", StringComparison.Ordinal).Should().BeLessThan(message.IndexOf("ShiftAssignment.Note", StringComparison.Ordinal),
            "missing lines come in ordinal order");
        message.Should().Contain("DELETE these stale lines").And.Contain("  Widget.Gone: recorded");
        message.Should().Contain("FIX these lines").And.Contain("ShiftAssignment.CreatedAt: the file says recorded, the rules make it ignored");
        message.Should().Contain("RULE:").And.Contain("secret -> redacted")
            .And.Contain("free text written for a RESTRICTED reader").And.Contain("-> changed-only")
            .And.Contain("already shown to everyone who sees that page stays recorded")
            .And.Contain("bookkeeping").And.Contain("ignored").And.Contain("AppUser");
    }

    [Fact]
    public void AnInventoryFileWithAnUnknownClassOrADuplicateLine_FailsLoudly()
    {
        var unknown = () => AuditCaptureCatalog.ParseInventory("Widget.Name: public");
        var duplicate = () => AuditCaptureCatalog.ParseInventory("Widget.Name: recorded\nWidget.Name: ignored");

        unknown.Should().Throw<FormatException>();
        duplicate.Should().Throw<FormatException>();
    }

    [Fact]
    public void TheAppUserAllowList_IsTheSevenPropertiesOfThePlan()
    {
        AuditCaptureCatalog.Inventory.Where(kv => kv.Key.StartsWith("AppUser.", StringComparison.Ordinal) && kv.Value == AuditPropertyClass.Recorded)
            .Select(kv => kv.Key[8..])
            .Should().BeEquivalentTo("CompanyId", "Role", "RoleTemplateId", "JobTypeId", "IsActive", "DisplayName", "Email");
    }

    [Fact]
    public void TheTwoShadowForeignKeys_AreIgnored()
    {
        AuditCaptureCatalog.Inventory["Announcement.CreatorId"].Should().Be(AuditPropertyClass.Ignored);
        AuditCaptureCatalog.Inventory["SwapRequest.ReviewerId"].Should().Be(AuditPropertyClass.Ignored);
    }
}
