using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Navigation;
using ShiftManager.Models.Support;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.Helpers.AuditCaptureKit;

namespace ShiftManager.Tests.UnitTests.Services.Audit;

/// <summary>
/// PT-26 / B2, plan 5.5.2: one golden change per allow-listed type. The model-only context tracks the entity, a property is changed (or the
/// entity is added / deleted), and the capture engine says what row it would write: action, entity type, key, desk, subject and the
/// changed property. The tenant (9) differs from every desk an entity names (3), so a row that took the wrong desk fails.
/// The property chosen per type is written in <see cref="Table"/>: a reviewer sees it, and the test cannot silently pick something else.
/// </summary>
public sealed class AuditCaptureCatalogGoldenTests
{
    private enum Mode { Modified, Added, Deleted }

    /// <summary>How the row's desk is expected to be taken.</summary>
    private enum Desk { Own, Tenant, EntityKey }

    /// <summary>One change: the property, the value it starts with (null: the type's default), and the value it ends with.</summary>
    private sealed record Change(string Property, object? From, object? To);

    private sealed record Golden(
        Type Type,
        string EntityType,
        Desk Desk,
        string? Subject,
        Mode Mode,
        Change[] Changes);

    private static Golden G(Type type, Desk desk, string? subject, params Change[] changes)
        => new(type, type.Name, desk, subject, Mode.Modified, changes);

    private static Golden X(Type type, string entityType, Desk desk, string? subject, Mode mode, params Change[] changes)
        => new(type, entityType, desk, subject, mode, changes);

    private static Change C(string property, object? to, object? from = null) => new(property, from, to);

    private static readonly Golden[] Table =
    {
        G(typeof(ShiftAssignment), Desk.Own, "UserId", C("Note", "swap ok")),
        G(typeof(ShiftInstance), Desk.Own, null, C("IsDetached", true, false)),
        G(typeof(ShiftType), Desk.Own, null, C("RowColor", "#445566", "#112233")),
        G(typeof(ShiftCategory), Desk.Tenant, null, C("Color", "x")),
        G(typeof(ShiftGrouping), Desk.Tenant, null, C("DisplayName", "x")),
        G(typeof(Chore), Desk.Own, "UserId", C("Notes", "x")),
        G(typeof(ChoreType), Desk.Tenant, null, C("Color", "x")),
        G(typeof(ChoreCategory), Desk.Tenant, null, C("Color", "x")),
        G(typeof(ChoreTemplate), Desk.Tenant, null, C("DefaultTitle", "x")),
        G(typeof(OnDuty), Desk.Tenant, "UserId", C("Notes", "x")),
        G(typeof(OnDutyTypeConfig), Desk.Tenant, null, C("Color", "x")),
        G(typeof(TimeOffRequest), Desk.Own, "UserId", C("Status", RequestStatus.Approved, RequestStatus.Pending)),
        G(typeof(SwapRequest), Desk.Own, "FromUserId", C("Status", RequestStatus.Approved, RequestStatus.Pending)),
        G(typeof(Grant), Desk.Tenant, "UserId", C("CanGive", true, false)),
        G(typeof(RoleTemplate), Desk.Tenant, null, C("CanBeAssignedByDefault", true, false)),
        G(typeof(RoleTemplateGrant), Desk.Tenant, null, C("CanGive", true, false)),
        G(typeof(CompanyMembership), Desk.Own, "UserId", C("DoesShifts", false, true)),
        G(typeof(AppUser), Desk.Own, "Id", C("Role", UserRole.Manager, UserRole.Employee)),
        X(typeof(Company), "company", Desk.EntityKey, null, Mode.Modified, C("DisplayName", "x")),
        X(typeof(Molecule), "molecule", Desk.Tenant, null, Mode.Modified, C("DisplayName", "x")),
        X(typeof(Area), "area", Desk.Tenant, null, Mode.Modified, C("DisplayName", "x")),
        G(typeof(JobType), Desk.Tenant, null, C("Color", "x")),
        G(typeof(ShiftTab), Desk.Tenant, null, C("IsActive", false, true), C("SortOrder", 1, 0)),
        X(typeof(ShiftTabCompany), "ShiftTabCompany", Desk.Own, null, Mode.Added),
        X(typeof(ShiftTabShiftType), "ShiftTabShiftType", Desk.Tenant, null, Mode.Added),
        X(typeof(ShiftTabCategory), "ShiftTabCategory", Desk.Tenant, null, Mode.Added),
        G(typeof(ShiftTabGroup), Desk.Tenant, null, C("SortOrder", 1, 0)),
        G(typeof(FeatureFlag), Desk.Own, "UserId", C("IsEnabled", false, true)),
        G(typeof(CompanySettings), Desk.Own, null, C("WeeklyCapOverride", 40)),
        G(typeof(MoleculeSettings), Desk.Tenant, null, C("WeeklyCapOverride", 40)),
        G(typeof(DeskHiddenShiftType), Desk.Own, null, C("HiddenByUserId", 5)),
        G(typeof(SidebarHideRule), Desk.Own, null, C("Name", "x")),
        G(typeof(SidebarHideRuleItem), Desk.Tenant, null, C("NavKey", "x")),
        G(typeof(ShiftProgram), Desk.Own, null, C("DefaultStaffingRequired", 2, 1)),
        G(typeof(ProgramDay), Desk.Tenant, null, C("StaffingRequired", 3)),
        G(typeof(MasterProgram), Desk.Own, null, C("Description", "x")),
        G(typeof(MasterProgramItem), Desk.Tenant, null, C("SortOrder", 1, 0)),
        G(typeof(HomeType), Desk.Own, null, C("Name", "Rotation B", "Rotation A")),
        G(typeof(HomeTypeOverride), Desk.Own, "UserId", C("OverridePatternJson", "x")),
        G(typeof(DutyRotation), Desk.Own, null, C("CurrentQueuePosition", 1, 0)),
        G(typeof(DutyRotationEntry), Desk.Tenant, "UserId", C("Position", 2, 1)),
        G(typeof(VacationApprovalRule), Desk.Own, null, C("MaxAutoApproveDays", 3, 0)),
        G(typeof(MoleculeApprovalSettings), Desk.Tenant, null, C("DualApprovalDayThreshold", 5, 7)),
        G(typeof(DistributionList), Desk.Own, null, C("Name", "x")),
        X(typeof(DistributionListMember), "DistributionListMember", Desk.Tenant, "UserId", Mode.Deleted),
        G(typeof(Announcement), Desk.Own, null, C("Title", "B", "A")),
        X(typeof(EmailTemplateCustomization), "EmailTemplate", Desk.Own, null, Mode.Modified, C("CustomMessage", "x")),
    };

    public static IEnumerable<object[]> TypeNames => Table.Select(g => new object[] { g.Type.Name });

    [Fact]
    public void TheTableCoversExactlyTheCatalogTypes()
    {
        Table.Select(g => g.Type).Should().BeEquivalentTo(AuditCaptureCatalog.Rules.Select(r => r.ClrType));
        AuditCaptureCatalog.Rules.Should().HaveCount(47);
        AuditCaptureCatalog.Rules.Select(r => r.CatalogName).Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [MemberData(nameof(TypeNames))]
    public void OneGoldenChangeWritesOneRowWithTheRightAction_Entity_Key_Desk_And_Subject(string typeName)
    {
        var golden = Table.Single(g => g.Type.Name == typeName);
        using var ctx = ModelOnlyContext();
        var entity = Build(ctx, golden);

        var rows = Rows(ctx);

        var row = rows.Should().ContainSingle().Subject;
        row.Action.Should().Be($"Auto:{golden.EntityType}:{golden.Mode}");
        row.EntityType.Should().Be(golden.EntityType);
        row.UserId.Should().Be(UserId);
        row.UserEmail.Should().Be("actor@test");
        row.CompanyId.Should().Be(golden.Desk switch { Desk.Own => AuditCaptureKit.Desk, Desk.EntityKey => EntityId, _ => Tenant });
        var composite = golden.Type == typeof(ShiftTabCompany) || golden.Type == typeof(ShiftTabShiftType) || golden.Type == typeof(ShiftTabCategory);
        row.EntityId.Should().Be(composite ? null : EntityId);
        row.SubjectUserId.Should().Be(golden.Subject switch { null => (int?)null, "Id" => EntityId, _ => UserId });
        var model = Model(row);
        model.Op.Should().Be(golden.Mode.ToString());
        if (golden.Mode == Mode.Modified)
            model.Changed.Should().Equal(golden.Changes.Select(c => c.Property).OrderBy(n => n, StringComparer.Ordinal));
        _ = entity;
    }

    [Theory]
    [MemberData(nameof(TypeNames))]
    public void TheChangedValuesAreWrittenBeforeAndAfter_ExceptTheTextOfAChangedOnlyProperty(string typeName)
    {
        var golden = Table.Single(g => g.Type.Name == typeName);
        if (golden.Mode != Mode.Modified)
            return; // Added / Deleted rows are checked by the dedicated tests below.
        using var ctx = ModelOnlyContext();
        Build(ctx, golden);

        var model = Model(Rows(ctx).Single());

        foreach (var change in golden.Changes)
        {
            var cls = AuditCaptureCatalog.Inventory[$"{golden.Type.Name}.{change.Property}"];
            if (cls == AuditPropertyClass.ChangedOnly)
            {
                model.After[change.Property].GetString().Should().Be("<changed>");
                model.Before[change.Property].GetString().Should().Be("<changed>");
                continue;
            }
            JsonEquals(model.After[change.Property], change.To).Should().BeTrue($"after.{change.Property} of {typeName}");
            if (change.From != null)
                JsonEquals(model.Before[change.Property], change.From).Should().BeTrue($"before.{change.Property} of {typeName}");
        }
        model.Before.Keys.Should().BeEquivalentTo(golden.Changes.Select(c => c.Property));
        model.After.Keys.Should().BeEquivalentTo(golden.Changes.Select(c => c.Property));
    }

    // ----- the golden rows of plan 5.5.2 that need more than the table --------------------------------------------------

    [Fact]
    public void ShiftAssignment_Modified_Note_NullToText_IsExactlyThePlansRow()
    {
        using var ctx = ModelOnlyContext();
        var a = Attach<ShiftAssignment>(ctx, x => { x.Id = EntityId; x.UserId = UserId; x.ShiftInstanceId = 31; x.CompanyId = AuditCaptureKit.Desk; });
        a.Note = "swap ok";

        var row = Rows(ctx).Single();

        row.Details.Should().Be("{\"v\":1,\"op\":\"Modified\",\"changed\":[\"Note\"],\"before\":{\"Note\":null},\"after\":{\"Note\":\"swap ok\"}}");
        row.Description.Should().Be("ShiftAssignment #41 changed: Note");
    }

    [Fact]
    public void ShiftAssignment_Added_HoldsTheValues_AndNoStampsNoRowVersion()
    {
        using var ctx = ModelOnlyContext();
        ctx.Add(new ShiftAssignment { Id = EntityId, UserId = UserId, ShiftInstanceId = 31, CompanyId = AuditCaptureKit.Desk });

        var row = Rows(ctx).Single();

        var model = Model(row);
        model.Op.Should().Be("Added");
        model.After.Keys.Should().BeEquivalentTo("CompanyId", "GeneratedByHomeTypeId", "Id", "IsTraineeShift", "Note", "ShiftInstanceId", "SourceTimeOffRequestId", "TraineeUserId", "UserId");
        JsonEquals(model.After["ShiftInstanceId"], 31).Should().BeTrue();
        JsonEquals(model.After["UserId"], UserId).Should().BeTrue();
        JsonEquals(model.After["IsTraineeShift"], false).Should().BeTrue();
        JsonEquals(model.After["Note"], null).Should().BeTrue();
        model.Before.Should().BeEmpty();
        row.EntityId.Should().Be(EntityId);
    }

    [Fact]
    public void ShiftAssignment_Added_Description_NeverSaysDeleted()
    {
        using var ctx = ModelOnlyContext();
        ctx.Add(new ShiftAssignment { Id = 31, UserId = UserId, ShiftInstanceId = 31, CompanyId = AuditCaptureKit.Desk });

        Rows(ctx).Single().Description.Should().Be("ShiftAssignment #31 added");
    }

    [Fact]
    public void ShiftAssignment_Deleted_KeepsTheLastValuesAndTheKey()
    {
        using var ctx = ModelOnlyContext();
        var a = Attach<ShiftAssignment>(ctx, x => { x.Id = EntityId; x.UserId = UserId; x.ShiftInstanceId = 31; x.Note = "kept"; x.CompanyId = AuditCaptureKit.Desk; });
        ctx.Remove(a);

        var row = Rows(ctx).Single();

        var model = Model(row);
        model.Op.Should().Be("Deleted");
        JsonEquals(model.Before["Note"], "kept").Should().BeTrue();
        model.After.Should().BeEmpty();
        row.EntityId.Should().Be(EntityId);
        row.Description.Should().Be("ShiftAssignment #41 deleted");
    }

    [Fact]
    public void ShiftType_RowColor_DescriptionNamesTheTypeWithItsId()
    {
        using var ctx = ModelOnlyContext();
        var t = Attach<ShiftType>(ctx, x => { x.Id = 412; x.NameEn = "Night North"; x.Key = "NN"; x.RowColor = "#112233"; x.CompanyId = AuditCaptureKit.Desk; });
        t.RowColor = "#445566";

        Rows(ctx).Single().Description.Should().Be("ShiftType Night North (412) changed: RowColor");
    }

    [Fact]
    public void HomeType_Rename_DescriptionHasTheNewName_AndAnUpdatedAtBumpAloneWritesNothing()
    {
        using var ctx = ModelOnlyContext();
        var h = Attach<HomeType>(ctx, x => { x.Id = EntityId; x.Name = "Rotation A"; x.CompanyId = AuditCaptureKit.Desk; });
        h.UpdatedAt = h.UpdatedAt.AddMinutes(5);
        Rows(ctx).Should().BeEmpty("UpdatedAt is bookkeeping");

        h.Name = "Rotation B";

        Rows(ctx).Single().Description.Should().Be("HomeType Rotation B (41) changed: Name");
    }

    [Fact]
    public void DistributionListMember_Deleted_HasTheTwoKeysAndNoAddedAt()
    {
        using var ctx = ModelOnlyContext();
        var m = Attach<DistributionListMember>(ctx, x => { x.Id = EntityId; x.DistributionListId = 5; x.UserId = UserId; });
        ctx.Remove(m);

        var model = Model(Rows(ctx).Single());

        model.Before.Keys.Should().Contain("DistributionListId").And.Contain("UserId").And.NotContain("AddedAt");
    }

    [Fact]
    public void ShiftTabShiftType_Added_HasNoEntityId_AndTheKeysInDetails()
    {
        using var ctx = ModelOnlyContext();
        ctx.Add(new ShiftTabShiftType { ShiftTabId = 5, ShiftTypeId = 9 });

        var row = Rows(ctx).Single();

        row.EntityId.Should().BeNull();
        row.Details.Should().Be("{\"v\":1,\"op\":\"Added\",\"after\":{\"ShiftTabId\":5,\"ShiftTypeId\":9,\"TabGroupId\":null}}");
        row.Description.Should().Be("ShiftTabShiftType added");
    }

    [Fact]
    public void MoleculeApprovalSettings_StampsAreAbsent_AndTheDeskIsTheTenant()
    {
        using var ctx = ModelOnlyContext();
        var s = Attach<MoleculeApprovalSettings>(ctx, x => { x.Id = EntityId; x.MoleculeId = 2; x.DualApprovalDayThreshold = 7; x.UpdatedByUserId = 1; });
        s.DualApprovalDayThreshold = 5;
        s.UpdatedAt = s.UpdatedAt.AddHours(1);
        s.UpdatedByUserId = 8;

        var row = Rows(ctx).Single();

        Model(row).Changed.Should().Equal("DualApprovalDayThreshold");
        row.CompanyId.Should().Be(Tenant);
    }

    [Fact]
    public void ShiftTab_TwoProperties_ChangedListIsInOrdinalOrder()
    {
        using var ctx = ModelOnlyContext();
        var t = Attach<ShiftTab>(ctx, x => { x.Id = EntityId; x.IsActive = true; x.SortOrder = 0; x.MoleculeId = 1; });
        t.SortOrder = 1;
        t.IsActive = false;

        Model(Rows(ctx).Single()).Changed.Should().Equal("IsActive", "SortOrder");
    }

    [Fact]
    public void Announcement_Title_IsRecordedAsValues()
    {
        using var ctx = ModelOnlyContext();
        var a = Attach<Announcement>(ctx, x => { x.Id = EntityId; x.Title = "A"; x.CompanyId = AuditCaptureKit.Desk; });
        a.Title = "B";

        var row = Rows(ctx).Single();

        row.Details.Should().Be("{\"v\":1,\"op\":\"Modified\",\"changed\":[\"Title\"],\"before\":{\"Title\":\"A\"},\"after\":{\"Title\":\"B\"}}");
    }

    // ----- desk and subject rules --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(typeof(ShiftType))]
    [InlineData(typeof(FeatureFlag))]
    [InlineData(typeof(SidebarHideRule))]
    public void AnOptionalDeskThatIsNotSet_FallsBackToTheTenant(Type type)
    {
        using var ctx = ModelOnlyContext();
        var entity = Activator.CreateInstance(type)!;
        type.GetProperty("Id")!.SetValue(entity, EntityId);
        ctx.Attach(entity);
        ctx.Entry(entity).Property(type == typeof(FeatureFlag) ? "IsEnabled" : type == typeof(ShiftType) ? "RowColor" : "Name").CurrentValue =
            type == typeof(FeatureFlag) ? (object)true : "x";

        Rows(ctx).Single().CompanyId.Should().Be(Tenant);
    }

    [Fact]
    public void AnEntityThatNamesNoDesk_AndNoTenant_IsDroppedAndReported()
    {
        using var ctx = ModelOnlyContext();
        var c = Attach<Chore>(ctx, x => { x.Id = EntityId; x.CompanyId = 0; });
        c.Notes = "x";
        var dropped = new List<string>();

        var rows = Rows(ctx, tenant: 0, dropped: (type, op) => dropped.Add($"{type}:{op}"));

        rows.Should().BeEmpty();
        dropped.Should().Equal("Chore:Modified");
    }

    [Fact]
    public void AnEntityWithDeskZero_FallsBackToTheTenant()
    {
        using var ctx = ModelOnlyContext();
        var c = Attach<Chore>(ctx, x => { x.Id = EntityId; x.CompanyId = 0; });
        c.Notes = "x";

        Rows(ctx).Single().CompanyId.Should().Be(Tenant);
    }

    [Fact]
    public void ADeletedDesk_FallsBackToTheTenant_BecauseItsIdIsNoLongerAForeignKey()
    {
        using var ctx = ModelOnlyContext();
        var company = Attach<Company>(ctx, x => { x.Id = EntityId; x.Name = "Gone"; x.DisplayName = "Gone"; });
        ctx.Remove(company);

        var row = Rows(ctx).Single();

        row.CompanyId.Should().Be(Tenant);
        row.Action.Should().Be("Auto:company:Deleted");
    }

    [Fact]
    public void AnAddedDesk_IsItsOwnDesk()
    {
        using var ctx = ModelOnlyContext();
        ctx.Add(new Company { Id = 77, Name = "New", DisplayName = "New" });

        Rows(ctx).Single().CompanyId.Should().Be(77);
    }

    [Fact]
    public void ACompanyScopedFeatureFlag_LandsOnThatDesk_AGlobalOneOnTheTenant()
    {
        using var ctx = ModelOnlyContext();
        var scoped = Attach<FeatureFlag>(ctx, x => { x.Id = 1; x.Name = "FF_X"; x.IsEnabled = true; x.CompanyId = AuditCaptureKit.Desk; });
        var global = Attach<FeatureFlag>(ctx, x => { x.Id = 2; x.Name = "FF_Y"; x.IsEnabled = true; });
        scoped.IsEnabled = false;
        global.IsEnabled = false;

        var rows = Rows(ctx).OrderBy(r => r.EntityId).ToList();

        rows.Select(r => r.CompanyId).Should().Equal(AuditCaptureKit.Desk, Tenant);
    }

    [Fact]
    public void ASwapRequest_HasNoUserId_ItsSubjectIsTheFromUser()
    {
        using var ctx = ModelOnlyContext();
        var s = Attach<SwapRequest>(ctx, x => { x.Id = EntityId; x.FromUserId = 12; x.CompanyId = AuditCaptureKit.Desk; });
        s.Status = RequestStatus.Approved;

        Rows(ctx).Single().SubjectUserId.Should().Be(12);
    }

    [Fact]
    public void AnAddedAppUser_HasItsOwnIdAsSubject_AndOnlyTheSevenAllowListedProperties()
    {
        using var ctx = ModelOnlyContext();
        ctx.Add(new AppUser { Id = 55, Email = "n@test", DisplayName = "New Person", CompanyId = AuditCaptureKit.Desk, Role = UserRole.Employee, IsActive = true, PasswordHash = new byte[] { 1 }, PasswordSalt = new byte[] { 2 }, Phone = "050" });

        var row = Rows(ctx).Single();

        row.SubjectUserId.Should().Be(55);
        row.EntityId.Should().Be(55);
        Model(row).After.Keys.Should().BeEquivalentTo("CompanyId", "DisplayName", "Email", "IsActive", "JobTypeId", "Role", "RoleTemplateId");
        row.Details.Should().NotContain("050");
    }

    [Fact]
    public void ADescriptionNeverHoldsAValue_OnlyTheNamesOfTheChangedProperties()
    {
        using var ctx = ModelOnlyContext();
        var t = Attach<ShiftType>(ctx, x => { x.Id = 412; x.NameEn = "Night North"; x.Key = "NN"; x.RowColor = "#112233"; x.CompanyId = AuditCaptureKit.Desk; });
        t.RowColor = "#445566";

        var row = Rows(ctx).Single();

        row.Description.Should().NotContain("#112233").And.NotContain("#445566");
    }

    [Fact]
    public void ALongName_IsCutInTheDescription()
    {
        using var ctx = ModelOnlyContext();
        var t = Attach<ShiftType>(ctx, x => { x.Id = 412; x.NameEn = new string('n', 300); x.Key = "NN"; x.CompanyId = AuditCaptureKit.Desk; });
        t.RowColor = "#445566";

        Rows(ctx).Single().Description.Length.Should().BeLessThan(200);
    }

    // ----- helper ----------------------------------------------------------------------------------------------------------

    /// <summary>Creates the golden entity (key, desk and subject set), puts it in the state the table says and applies the change.</summary>
    private static object Build(AppDbContext ctx, Golden golden)
    {
        var type = golden.Type;
        var entity = Activator.CreateInstance(type)!;
        void Set(string name, object? value)
        {
            var p = type.GetProperty(name);
            if (p != null) p.SetValue(entity, value);
        }

        if (type == typeof(ShiftTabCompany)) { Set("ShiftTabId", 5); Set("CompanyId", AuditCaptureKit.Desk); }
        else if (type == typeof(ShiftTabShiftType)) { Set("ShiftTabId", 5); Set("ShiftTypeId", 9); }
        else if (type == typeof(ShiftTabCategory)) { Set("ShiftTabId", 5); Set("ShiftCategoryId", 7); }
        else Set("Id", EntityId);

        switch (golden.Desk)
        {
            case Desk.Own:
                Set("CompanyId", AuditCaptureKit.Desk);
                Set("DeskCompanyId", AuditCaptureKit.Desk);
                break;
        }
        if (golden.Subject is { } subject && subject != "Id")
            Set(subject, UserId);
        if (type == typeof(DistributionListMember)) Set("DistributionListId", 5);
        if (type == typeof(Company)) { Set("Name", "Desk"); Set("DisplayName", "Desk"); }
        foreach (var change in golden.Changes)
            if (change.From != null)
                Set(change.Property, change.From);

        switch (golden.Mode)
        {
            case Mode.Added:
                ctx.Add(entity);
                break;
            case Mode.Deleted:
                ctx.Attach(entity);
                ctx.Remove(entity);
                break;
            default:
                ctx.Attach(entity);
                foreach (var change in golden.Changes)
                    ctx.Entry(entity).Property(change.Property).CurrentValue = change.To;
                break;
        }
        return entity;
    }
}
