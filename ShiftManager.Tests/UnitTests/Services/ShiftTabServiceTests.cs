using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Real-SQLite coverage for the reshaped <see cref="ShiftTabService"/> (calendar "tabs" / לשונית):
/// (molecule, jobtype)-scoped CRUD + dual NameEn/NameHe uniqueness, many-to-many company + shift-type
/// membership (replace-set + cross-molecule/scope rejection), usage counts, per-(user,molecule,jobtype)
/// last-tab memory, and delete cascade (company + shift-type join rows drop, remembered pref → SetNull).
/// </summary>
public sealed class ShiftTabServiceTests
{
    // Molecule 1 (jobtypes 10,11) owns companies 1,2,3; molecule 2 owns company 4.
    private static async Task SeedHierarchyAsync(SqliteDbContextFixture f)
    {
        f.Db.Projects.Add(new Project { Id = 1, Name = "P", DisplayName = "P" });
        f.Db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        f.Db.Molecules.AddRange(
            new Molecule { Id = 1, AreaId = 1, Name = "M1", DisplayName = "M1" },
            new Molecule { Id = 2, AreaId = 1, Name = "M2", DisplayName = "M2" });
        f.Db.JobTypes.AddRange(
            new JobType { Id = 10, AreaId = 1, Name = "Alhut" },
            new JobType { Id = 11, AreaId = 1, Name = "Text" });
        f.Db.Companies.AddRange(
            new Company { Id = 1, Name = "Co1", Slug = "co1", MoleculeId = 1 },
            new Company { Id = 2, Name = "Co2", Slug = "co2", MoleculeId = 1 },
            new Company { Id = 3, Name = "Co3", Slug = "co3", MoleculeId = 1 },
            new Company { Id = 4, Name = "Co4", Slug = "co4", MoleculeId = 2 });
        await f.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task Create_Is_Unique_Per_MoleculeJobtype_Over_Both_Names_But_Reusable_Across_Scope()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);

        (await svc.CreateAsync(1, 10, "Geo", "גאו")).Should().NotBeNull();
        (await svc.CreateAsync(1, 10, "Geo", "אחר")).Should().BeNull("NameEn already used in (mol1, Alhut)");
        (await svc.CreateAsync(1, 10, "Other", "גאו")).Should().BeNull("NameHe already used in (mol1, Alhut)");
        (await svc.CreateAsync(1, 11, "Geo", "גאו")).Should().NotBeNull("free in a different jobtype");
        (await svc.CreateAsync(2, 10, "Geo", "גאו")).Should().NotBeNull("free in a different molecule");
        (await svc.CreateAsync(1, null, "Tech", "טכני")).Should().NotBeNull("null jobtype (Tech) is allowed");
    }

    [Fact]
    public async Task Create_NullJobtype_DualName_Uniqueness_Enforced_By_Service_And_FilteredIndex()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);

        (await svc.CreateAsync(1, null, "Tech", "טכני")).Should().NotBeNull("first null-jobtype (Tech) tab");
        // Service pre-check catches the dup (EF compiles JobTypeId == (int?)null to IS NULL).
        (await svc.CreateAsync(1, null, "Tech", "אחר")).Should().BeNull("NameEn reused in (mol1, null-jobtype)");
        (await svc.CreateAsync(1, null, "Other", "טכני")).Should().BeNull("NameHe reused in (mol1, null-jobtype)");
        // A same-named tab under a real jobtype is still allowed — the filter only covers JobTypeId IS NULL.
        (await svc.CreateAsync(1, 10, "Tech", "טכני")).Should().NotBeNull("same name is free under a real jobtype");

        // DB BACKSTOP: a direct insert bypassing the service (the concurrency path) must be rejected by the
        // JobTypeId-IS-NULL filtered unique index. Without it, SQLite treats the two NULL JobTypeIds as
        // distinct and both rows persist — the regression this fix closes.
        f.Db.ShiftTabs.Add(new ShiftTab { MoleculeId = 1, JobTypeId = null, NameEn = "Tech", NameHe = "שונה" });
        var act = async () => await f.Db.SaveChangesAsync();
        await act.Should().ThrowAsync<DbUpdateException>("the null-jobtype filtered unique index blocks a duplicate NameEn");
    }

    [Fact]
    public async Task GetTabsForMolecule_Is_Scoped_To_Jobtype_And_Ordered()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        await svc.CreateAsync(1, 10, "Bravo", "ב");
        await svc.CreateAsync(1, 10, "Alpha", "א");
        await svc.CreateAsync(1, 11, "TextTab", "טקסט");

        var alhut = await svc.GetTabsForMoleculeAsync(1, 10);
        alhut.Select(t => t.NameEn).Should().ContainInOrder("Bravo", "Alpha"); // SortOrder (insertion) then NameEn
        alhut.Should().OnlyContain(t => t.JobTypeId == 10);
        (await svc.GetTabsForMoleculeAsync(1, 11)).Should().ContainSingle(t => t.NameEn == "TextTab");
        (await svc.GetTabsForMoleculeAsync(1, null)).Should().BeEmpty("no null-jobtype tabs in mol1");
    }

    [Fact]
    public async Task Rename_Updates_Names_Color_Priority_And_Rejects_Collision()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        await svc.CreateAsync(1, 10, "Geo", "גאו");
        var b = await svc.CreateAsync(1, 10, "Tacti", "טקטי");

        (await svc.RenameAsync(b!.Id, "Geo", "טקטי", null, true)).Should().BeFalse("NameEn collides in scope");
        (await svc.RenameAsync(b.Id, "Tacti", "גאו", null, true)).Should().BeFalse("NameHe collides in scope");
        (await svc.RenameAsync(b.Id, "Tacti2", "טקטי2", "#ff0000", false)).Should().BeTrue();

        f.Db.ChangeTracker.Clear();
        var reloaded = await svc.GetTabAsync(b.Id);
        reloaded!.NameEn.Should().Be("Tacti2");
        reloaded.NameHe.Should().Be("טקטי2");
        reloaded.Color.Should().Be("#ff0000");
        reloaded.PrioritizeCompanyUsers.Should().BeFalse();
        reloaded.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task NewTab_Defaults_PrioritizeCompanyUsers_On_And_Stamps_Audit()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        var tab = await svc.CreateAsync(1, 10, "Geo", "גאו", createdByUserId: 42);
        tab!.PrioritizeCompanyUsers.Should().BeTrue("UD3 default ON");
        tab.CreatedByUserId.Should().Be(42);
    }

    [Fact]
    public async Task SetCompanies_Replaces_Membership_Allows_ManyTabs_And_Rejects_CrossMolecule()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        var geo = await svc.CreateAsync(1, 10, "Geo", "גאו");
        var tacti = await svc.CreateAsync(1, 10, "Tacti", "טקטי");

        (await svc.SetCompaniesForTabAsync(geo!.Id, new[] { 1, 2 })).Should().BeTrue();
        (await svc.SetCompaniesForTabAsync(tacti!.Id, new[] { 1 })).Should().BeTrue("a company may be on many tabs now");
        (await svc.GetCompanyIdsForTabAsync(geo.Id)).Should().BeEquivalentTo(new[] { 1, 2 });
        (await svc.GetCompanyIdsForTabAsync(tacti.Id)).Should().BeEquivalentTo(new[] { 1 });

        (await svc.SetCompaniesForTabAsync(geo.Id, new[] { 2, 3 })).Should().BeTrue("replace-set");
        (await svc.GetCompanyIdsForTabAsync(geo.Id)).Should().BeEquivalentTo(new[] { 2, 3 });

        (await svc.SetCompaniesForTabAsync(geo.Id, new[] { 4 })).Should().BeFalse("company 4 is in molecule 2 (IDOR)");
        (await svc.GetCompanyIdsForTabAsync(geo.Id)).Should().BeEquivalentTo(new[] { 2, 3 }, "rejected — membership unchanged");

        (await svc.SetCompaniesForTabAsync(geo.Id, System.Array.Empty<int>())).Should().BeTrue("empty = no restriction");
        (await svc.GetCompanyIdsForTabAsync(geo.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task GetInTabUserIds_Tags_By_Primary_Company_And_Membership_Not_Membership_Only()
    {
        // Regression (E2E BUG #1): inTab must include users whose PRIMARY AppUser.CompanyId is a tab company,
        // even with NO CompanyMembership row (the common case — the candidate list is keyed on primary company).
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        f.Db.Users.AddRange(
            new AppUser { Id = 100, Email = "u100@t", DisplayName = "U100", CompanyId = 1, Role = UserRole.Employee }, // primary in tab, NO membership
            new AppUser { Id = 101, Email = "u101@t", DisplayName = "U101", CompanyId = 3, Role = UserRole.Employee }, // primary not in tab
            new AppUser { Id = 102, Email = "u102@t", DisplayName = "U102", CompanyId = 3, Role = UserRole.Employee }, // primary out, active membership in tab
            new AppUser { Id = 103, Email = "u103@t", DisplayName = "U103", CompanyId = 3, Role = UserRole.Employee }); // primary out, soft-deleted membership in tab
        f.Db.CompanyMemberships.AddRange(
            new CompanyMembership { UserId = 102, CompanyId = 1, IsPrimary = false, IsDeleted = false },
            new CompanyMembership { UserId = 103, CompanyId = 1, IsPrimary = false, IsDeleted = true });
        await f.Db.SaveChangesAsync();

        var svc = new ShiftTabService(f.Db);
        var geo = await svc.CreateAsync(1, 10, "Geo", "גאו");
        await svc.SetCompaniesForTabAsync(geo!.Id, new[] { 1, 2 });

        var inTab = await svc.GetInTabUserIdsAsync(geo.Id, new[] { 100, 101, 102, 103 });
        inTab.Should().Contain(100, "primary company (Co1) is a tab company — even with no membership row");
        inTab.Should().Contain(102, "active membership sits in a tab company");
        inTab.Should().NotContain(101, "neither primary nor membership is in the tab");
        inTab.Should().NotContain(103, "the tab-company membership is soft-deleted");
    }

    [Fact]
    public async Task SetShiftTypes_Replaces_Membership_And_Rejects_OutOfScope()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        // Plan 11 C1 gap 1: the refusal case is ANOTHER area's area-wide type (Area 2); an area-wide type of the molecule's own
        // area is now accepted (SetShiftTypes_AcceptsAnAreaWideTypeOfTheMoleculesOwnArea).
        f.Db.Areas.Add(new Area { Id = 2, ProjectId = 1, Name = "A2", DisplayName = "A2" });
        await f.Db.SaveChangesAsync();
        f.Db.ShiftTypes.AddRange(
            new ShiftType { Id = 100, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = 10, Key = "MORNING" },
            new ShiftType { Id = 101, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = null, Key = "OFFLINE" },
            new ShiftType { Id = 200, Scope = ShiftScope.Molecule, MoleculeId = 2, JobTypeId = 10, Key = "MORNING" },
            new ShiftType { Id = 300, Scope = ShiftScope.Area, AreaId = 2, Key = "AREA_DUTY" });
        await f.Db.SaveChangesAsync();
        var svc = new ShiftTabService(f.Db);
        var geo = await svc.CreateAsync(1, 10, "Geo", "גאו");

        (await svc.SetShiftTypesForTabAsync(geo!.Id, new[] { 100, 101 })).Should().BeTrue("in molecule; jobtype match or null");
        (await svc.GetShiftTypeIdsForTabAsync(geo.Id)).Should().BeEquivalentTo(new[] { 100, 101 });

        (await svc.SetShiftTypesForTabAsync(geo.Id, new[] { 200 })).Should().BeFalse("shift type in molecule 2");
        (await svc.SetShiftTypesForTabAsync(geo.Id, new[] { 300 })).Should().BeFalse("an area-wide type of ANOTHER area is not on this calendar");
        (await svc.GetShiftTypeIdsForTabAsync(geo.Id)).Should().BeEquivalentTo(new[] { 100, 101 }, "rejected — unchanged");
    }

    // Plan 11 C1 gap 1, the deliberate flip of the refusal this file used to assert for type 300 (AreaId = 1).
    [Fact]
    public async Task SetShiftTypes_AcceptsAnAreaWideTypeOfTheMoleculesOwnArea()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        f.Db.ShiftTypes.AddRange(
            new ShiftType { Id = 100, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = 10, Key = "MORNING" },
            new ShiftType { Id = 300, Scope = ShiftScope.Area, AreaId = 1, Key = "AREA_DUTY" });
        await f.Db.SaveChangesAsync();
        var svc = new ShiftTabService(f.Db);
        var geo = await svc.CreateAsync(1, 10, "Geo", "גאו");

        int[] both = { 100, 300 };
        (await svc.SetShiftTypesForTabAsync(geo!.Id, both)).Should().BeTrue("the area's overlay is part of the molecule's calendar");
        (await svc.GetShiftTypeIdsForTabAsync(geo.Id)).Should().BeEquivalentTo(both);
    }

    [Fact]
    public async Task GetUsage_Counts_ShiftType_And_Company_Join_Rows()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        f.Db.ShiftTypes.Add(new ShiftType { Id = 100, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = 10, Key = "MORNING" });
        await f.Db.SaveChangesAsync();
        var svc = new ShiftTabService(f.Db);
        var geo = await svc.CreateAsync(1, 10, "Geo", "גאו");
        await svc.SetCompaniesForTabAsync(geo!.Id, new[] { 1, 2 });
        await svc.SetShiftTypesForTabAsync(geo.Id, new[] { 100 });

        var (shiftTypeCount, companyCount, dayNoteCount) = await svc.GetUsageAsync(geo.Id);
        shiftTypeCount.Should().Be(1);
        companyCount.Should().Be(2);
    }

    [Fact]
    public async Task Delete_Cascades_Company_And_ShiftType_Joins_And_Clears_RememberedPref()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        f.Db.ShiftTypes.Add(new ShiftType { Id = 100, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = 10, Key = "MORNING" });
        await f.Db.SaveChangesAsync();
        var svc = new ShiftTabService(f.Db);
        var geo = await svc.CreateAsync(1, 10, "Geo", "גאו");
        await svc.SetCompaniesForTabAsync(geo!.Id, new[] { 1 });
        await svc.SetShiftTypesForTabAsync(geo.Id, new[] { 100 });
        await svc.SetLastTabAsync(userId: 10, moleculeId: 1, jobTypeId: 10, tabId: geo.Id);

        (await svc.DeleteAsync(geo.Id)).Should().BeTrue();

        f.Db.ChangeTracker.Clear();
        (await f.Db.ShiftTabCompanies.CountAsync(tc => tc.ShiftTabId == geo.Id)).Should().Be(0, "company links cascade");
        (await f.Db.ShiftTabShiftTypes.CountAsync(x => x.ShiftTabId == geo.Id)).Should().Be(0, "shift-type links cascade");
        (await f.Db.ShiftTypes.FindAsync(100)).Should().NotBeNull("the shift type itself is untouched");
        (await svc.GetLastTabAsync(10, 1, 10)).Should().BeNull("remembered pref reverts (FK SetNull)");
    }

    [Fact]
    public async Task LastTab_Memory_Is_Isolated_Per_UserMoleculeJobtype_Including_NullJobtype()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        var geo = await svc.CreateAsync(1, 10, "Geo", "גאו");
        var tech = await svc.CreateAsync(1, null, "Tech", "טכני");

        (await svc.GetLastTabAsync(10, 1, 10)).Should().BeNull("no preference yet");

        await svc.SetLastTabAsync(10, 1, 10, geo!.Id);
        (await svc.GetLastTabAsync(10, 1, 10)).Should().Be(geo.Id);
        (await svc.GetLastTabAsync(10, 1, 11)).Should().BeNull("different jobtype");
        (await svc.GetLastTabAsync(10, 1, null)).Should().BeNull("different (null) jobtype");

        await svc.SetLastTabAsync(10, 1, null, tech!.Id); // null-jobtype (Tech) scope
        (await svc.GetLastTabAsync(10, 1, null)).Should().Be(tech.Id);

        await svc.SetLastTabAsync(10, 1, 10, null); // explicit clear
        (await svc.GetLastTabAsync(10, 1, 10)).Should().BeNull();
        (await svc.GetLastTabAsync(11, 1, 10)).Should().BeNull("different user");
    }

    [Fact]
    public async Task GetShiftTypeTabMap_EmptySelectionTab_MapsAllMoleculeJobtypeShiftTypes()
    {
        // molecule 1, jobtype 10: shift types A(100),B(101) jobtype 10 + shared S(102, jobtype null) + home H(103).
        // Tab "Geo" selects only A; tab "Wide" selects nothing (empty = all).
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        f.Db.ShiftTypes.AddRange(
            new ShiftType { Id = 100, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = 10, Key = "MORNING" },       // A
            new ShiftType { Id = 101, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = 10, Key = "NIGHT" },         // B
            new ShiftType { Id = 102, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = null, Key = "CUSTOM_SHARED" },// S (shared, null jobtype)
            new ShiftType { Id = 103, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = 10, Key = "HOME" });         // H
        await f.Db.SaveChangesAsync();
        var svc = new ShiftTabService(f.Db);

        var geo = await svc.CreateAsync(1, 10, "Geo", "גאו");
        var wide = await svc.CreateAsync(1, 10, "Wide", "רחב");
        (await svc.SetShiftTypesForTabAsync(geo!.Id, new[] { 100 })).Should().BeTrue();
        // wide: leave empty (= all)

        var map = await svc.GetShiftTypeTabMapAsync(1, 10);

        map[100].Should().BeEquivalentTo(new[] { geo.Id, wide!.Id });  // A on Geo (explicit) + Wide (empty=all)
        map[101].Should().Contain(wide.Id);                            // B only on Wide (empty=all), NOT Geo
        map[101].Should().NotContain(geo.Id);
        map[102].Should().BeEquivalentTo(new[] { geo.Id, wide.Id });   // shared null-jobtype maps to EVERY tab (PF7)
        map[103].Should().BeEquivalentTo(new[] { geo.Id, wide.Id });   // HOME maps to EVERY tab (PF7)
    }

    [Fact]
    public async Task GetShiftTypeTabMap_TechNullJobtype_HonorsExplicitSelection_ExceptHomeOffline()
    {
        // Tech molecule: EVERY shift type is null-jobtype. The "shared null-jobtype = always shown" clause
        // must be gated on the calendar jobtype context (null here) — otherwise a Tech tab's explicit shift
        // selection is swallowed (all shifts always show). HOME/OFFLINE stay always-shown by KEY. This is the
        // "make Tech tabs filter" fix; without it map[201] would (wrongly) contain the tab.
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        f.Db.ShiftTypes.AddRange(
            new ShiftType { Id = 200, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = null, Key = "HANAVA" },            // Tech A
            new ShiftType { Id = 201, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = null, Key = "DELTA" },             // Tech B
            new ShiftType { Id = 202, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = null, Key = ShiftType.KEY_HOME },   // HOME
            new ShiftType { Id = 203, Scope = ShiftScope.Molecule, MoleculeId = 1, JobTypeId = null, Key = ShiftType.KEY_OFFLINE });// OFFLINE
        await f.Db.SaveChangesAsync();
        var svc = new ShiftTabService(f.Db);

        var techTab = await svc.CreateAsync(1, null, "TechTab", "טכני");
        (await svc.SetShiftTypesForTabAsync(techTab!.Id, new[] { 200 })).Should().BeTrue();

        var map = await svc.GetShiftTypeTabMapAsync(1, null);

        map[200].Should().Contain(techTab.Id, "explicitly selected");
        map[201].Should().NotContain(techTab.Id, "not selected — a Tech tab now honors its selection");
        map[202].Should().Contain(techTab.Id, "HOME always shows by key (PF7)");
        map[203].Should().Contain(techTab.Id, "OFFLINE always shows by key (PF7)");
    }

    [Fact]
    public async Task GetInTabUserIds_MembershipAware_IncludesMultiCompanyUser()
    {
        // Tab companies = {City=1}. User U primary company = Tzafona(2) but has a CompanyMembership in City(1).
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        f.Db.Users.Add(new AppUser { Id = 500, CompanyId = 2, Email = "u@test.com", DisplayName = "U", Role = UserRole.Employee, IsActive = true });
        f.Db.CompanyMemberships.Add(new CompanyMembership { UserId = 500, CompanyId = 1 }); // DoesShifts membership in City
        await f.Db.SaveChangesAsync();
        var svc = new ShiftTabService(f.Db);
        var tab = await svc.CreateAsync(1, 10, "Geo", "גאו");
        (await svc.SetCompaniesForTabAsync(tab!.Id, new[] { 1 })).Should().BeTrue();

        var inTab = await svc.GetInTabUserIdsAsync(tab.Id, new[] { 500 });

        inTab.Should().Contain(500);   // in-tab via membership, NOT primary company (PRI-2)
    }

    [Fact]
    public async Task GetInTabUserIds_NullTab_ReturnsEmpty()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        await SeedHierarchyAsync(f);
        var svc = new ShiftTabService(f.Db);
        (await svc.GetInTabUserIdsAsync(null, new[] { 1, 2, 3 })).Should().BeEmpty();
    }

    [Fact]
    public void Coverage_Lists_ShiftTypes_In_No_Tab_And_Ignores_EmptyTabs()
    {
        // allShiftTypeIds = {1,2,3}; tabA covers {1}; nothing else → {2,3} uncovered.
        var allIds = new[] { 1, 2, 3 };
        var tabSets = new List<HashSet<int>> { new() { 1 } };            // one configured tab
        var uncovered = ShiftManager.Pages.Admin.Organization.Tabs.IndexModel.ComputeUncovered(allIds, tabSets);
        uncovered.Should().BeEquivalentTo(new[] { 2, 3 });

        // If ANY tab is empty (= all), coverage is complete → no warning.
        var withEmpty = new List<HashSet<int>> { new() { 1 }, new HashSet<int>() };
        ShiftManager.Pages.Admin.Organization.Tabs.IndexModel.ComputeUncovered(allIds, withEmpty)
            .Should().BeEmpty();
    }
}
