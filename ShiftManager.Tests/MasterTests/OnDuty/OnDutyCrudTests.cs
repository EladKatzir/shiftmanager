using ShiftManager.Tests.Helpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.MasterTests.Infrastructure;

namespace ShiftManager.Tests.MasterTests.OnDuty;

/// <summary>
/// Tests for OnDutyService CRUD operations.
/// OnDutyService is auth-gated via IGrantService (AssignHakamDuties/AssignKatzinDuties)
/// and has feature-flag-gated rank eligibility checks.
/// OnDuty is global (no CompanyId, no tenant query filter).
/// </summary>
public class OnDutyCrudTests : MasterTestBase
{
    public OnDutyCrudTests(MasterTestFixture fixture) : base(fixture) { }

    // ================================================================
    // HELPER: Create OnDutyService with configurable grant + feature flags
    // ================================================================

    private OnDutyService CreateOnDutyServiceWithGrants(
        int currentUserId, int tenantCompanyId,
        bool canManageHakam = true, bool canManageKatzin = true,
        bool enforceRankEligibility = false, bool adminAccess = false)
    {
        var httpContextMock = CreateHttpContextAccessor(currentUserId, tenantCompanyId);
        var directorService = Mock.Of<IDirectorService>();

        var grantMock = new Mock<IGrantService> { CallBase = true }; // OC-PERF: GetCompanyScopeMatchesAsync is a default interface method over HasGrantWithScopeAsync
        grantMock.Setup(g => g.HasGrantAsync(currentUserId, "AssignHakamDuties"))
            .ReturnsAsync(canManageHakam);
        grantMock.Setup(g => g.HasGrantAsync(currentUserId, "AssignKatzinDuties"))
            .ReturnsAsync(canManageKatzin);
        grantMock.Setup(g => g.HasGrantForCompanyAsync(currentUserId, "AssignHakamDuties", It.IsAny<int>()))
            .ReturnsAsync(canManageHakam);
        grantMock.Setup(g => g.HasGrantForCompanyAsync(currentUserId, "AssignKatzinDuties", It.IsAny<int>()))
            .ReturnsAsync(canManageKatzin);
        // P0-07: the per-target duty rule asks HasGrantWithScopeAsync(actor, key, companyId: target's desk,
        // targetUserId: target); these CRUD tests model grants that cover every target.
        grantMock.Setup(g => g.HasGrantWithScopeAsync(currentUserId, "AssignHakamDuties", It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(canManageHakam);
        grantMock.Setup(g => g.HasGrantWithScopeAsync(currentUserId, "AssignKatzinDuties", It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(canManageKatzin);
        grantMock.Setup(g => g.HasGrantAsync(currentUserId, "AdminAccess")).ReturnsAsync(adminAccess);

        var logger = Mock.Of<ILogger<OnDutyService>>();

        var featureFlagMock = new Mock<IFeatureFlagService>();
        featureFlagMock.Setup(f => f.IsEnabledAsync(
                Data.SeedData.FeatureFlagSeed.Flags.EnforceRankEligibility,
                It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(enforceRankEligibility);

        return new OnDutyService(
            Db, httpContextMock, directorService,
            grantMock.Object, logger, featureFlagMock.Object,
            BusyServiceMockFactory.Real(Db));
    }

    // ================================================================
    // CREATE TESTS
    // ================================================================

    [Fact]
    public async Task CreateOnDuty_Hakam_Succeeds()
    {
        var lead = GetTestUser("Tzafona", "Lead");
        var employee = GetTestUser("Tzafona", "Employee");
        var service = CreateOnDutyServiceWithGrants(lead.Id, lead.CompanyId);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(50));

        var (success, message, onDuty, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Hakam);

        success.Should().BeTrue(message);
        onDuty.Should().NotBeNull();
        onDuty!.UserId.Should().Be(employee.Id);
        onDuty.Date.Should().Be(date);
        onDuty.Type.Should().Be(OnDutyType.Hakam);
        onDuty.CreatedBy.Should().Be(lead.Id);
        onDuty.CanceledAt.Should().BeNull();

        TrackEntity(onDuty);
    }

    [Fact]
    public async Task CreateOnDuty_Lead_Succeeds()
    {
        var lead = GetTestUser("Tzafona", "Lead");
        var employee = GetTestUser("Tzafona", "Employee");
        var service = CreateOnDutyServiceWithGrants(lead.Id, lead.CompanyId);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(51));

        var (success, _, onDuty, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Lead);

        success.Should().BeTrue();
        onDuty!.Type.Should().Be(OnDutyType.Lead);

        TrackEntity(onDuty);
    }

    [Fact]
    public async Task CreateOnDuty_WithNotes_PersistsNotes()
    {
        var lead = GetTestUser("Tzafona", "Lead");
        var employee = GetTestUser("Tzafona", "Employee");
        var service = CreateOnDutyServiceWithGrants(lead.Id, lead.CompanyId);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(52));

        var (success, _, onDuty, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Hakam, notes: "Special instructions");

        success.Should().BeTrue();
        onDuty!.Notes.Should().Be("Special instructions");

        TrackEntity(onDuty);
    }

    // ================================================================
    // CANCEL TESTS
    // ================================================================

    [Fact]
    public async Task CancelOnDuty_ExistingAssignment_Succeeds()
    {
        var lead = GetTestUser("Tzafona", "Lead");
        var employee = GetTestUser("Tzafona", "Employee");
        var service = CreateOnDutyServiceWithGrants(lead.Id, lead.CompanyId);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(53));

        var (_, _, onDuty, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Hakam);
        TrackEntity(onDuty!);

        var (success, _) = await service.CancelOnDutyAsync(onDuty!.Id);

        success.Should().BeTrue();

        var canceled = await Db.OnDuties.FindAsync(onDuty.Id);
        canceled!.CanceledAt.Should().NotBeNull();
        canceled.CanceledBy.Should().Be(lead.Id);
    }

    [Fact]
    public async Task CancelOnDuty_AlreadyCanceled_Fails()
    {
        var lead = GetTestUser("Tzafona", "Lead");
        var employee = GetTestUser("Tzafona", "Employee");
        var service = CreateOnDutyServiceWithGrants(lead.Id, lead.CompanyId);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(54));

        var (_, _, onDuty, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Hakam);
        TrackEntity(onDuty!);

        await service.CancelOnDutyAsync(onDuty!.Id);
        var (success, _) = await service.CancelOnDutyAsync(onDuty.Id);

        success.Should().BeFalse();
    }

    // ================================================================
    // CONFLICT DETECTION TESTS
    // ================================================================

    [Fact]
    public async Task HasActiveOnDutyOnDate_WithExisting_ReturnsTrue()
    {
        var lead = GetTestUser("Tzafona", "Lead");
        var employee = GetTestUser("Tzafona", "Employee");
        var service = CreateOnDutyServiceWithGrants(lead.Id, lead.CompanyId);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(55));

        var (_, _, onDuty, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Hakam);
        TrackEntity(onDuty!);

        var hasOnDuty = await service.HasActiveOnDutyOnDateAsync(
            employee.Id, date, OnDutyType.Hakam);
        hasOnDuty.Should().BeTrue();
    }

    [Fact]
    public async Task CreateOnDuty_DuplicateOnSameDateAndType_ReturnsOverrideableWarning()
    {
        // Severity policy (2026-05-03): same-resource duplicate is an overrideable warning
        // (not a hard error). Without an override token the call returns BUSY_OVERRIDE_REQUIRED.
        var lead = GetTestUser("Tzafona", "Lead");
        var employee = GetTestUser("Tzafona", "Employee");
        var service = CreateOnDutyServiceWithGrants(lead.Id, lead.CompanyId);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(56));

        var (success1, _, onDuty1, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Hakam);
        TrackEntity(onDuty1!);

        var (success2, message, _, validation, overrideToken) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Hakam);

        success1.Should().BeTrue();
        success2.Should().BeFalse();
        message.Should().Be("BUSY_OVERRIDE_REQUIRED");
        validation!.Warnings.Should().Contain(w => w.Key == "DUPLICATE_ONDUTY");
        overrideToken.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task CreateOnDuty_SameDateDifferentType_SucceedsWithForceAssign()
    {
        // Per the 2026-05-03 severity policy, same-day cross-type assignments emit an
        // overrideable ONDUTY_CONFLICT. forceAssign: true preserves the original
        // "two on-duty types same day are allowed" intent under explicit operator override.
        var lead = GetTestUser("Tzafona", "Lead");
        var employee = GetTestUser("Tzafona", "Employee");
        var service = CreateOnDutyServiceWithGrants(lead.Id, lead.CompanyId);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(57));

        var (success1, _, onDuty1, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Hakam);
        TrackEntity(onDuty1!);

        var (success2, _, onDuty2, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Lead, forceAssign: true);
        if (onDuty2 != null) TrackEntity(onDuty2);

        success1.Should().BeTrue();
        success2.Should().BeTrue();
    }

    // ================================================================
    // AUTHORIZATION TESTS
    // ================================================================

    [Fact]
    public async Task CreateOnDuty_WithoutPermission_Fails()
    {
        var employee = GetTestUser("Tzafona", "Employee");
        var service = CreateOnDutyServiceWithGrants(
            employee.Id, employee.CompanyId,
            canManageHakam: false, canManageKatzin: false);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(58));

        var (success, message, _, _, _) = await service.CreateOnDutyAsync(
            employee.Id, date, OnDutyType.Hakam);

        success.Should().BeFalse();
        message.Should().Contain("permission");
    }

    [Fact]
    public async Task CreateOnDuty_NonExistentAssignee_Fails()
    {
        var lead = GetTestUser("Tzafona", "Lead");
        // P0-07: a target that does not exist is AdminAccess only under the per-target rule; AdminAccess lets the
        // call reach the BusyService USER_NOT_FOUND hard error this test is about.
        var service = CreateOnDutyServiceWithGrants(lead.Id, lead.CompanyId, adminAccess: true);
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(59));

        var (success, message, _, validation, _) = await service.CreateOnDutyAsync(
            99999, date, OnDutyType.Hakam);

        success.Should().BeFalse();
        message.Should().Be("USER_NOT_FOUND");
        validation!.Errors.Should().Contain(e => e.Key == "USER_NOT_FOUND");
    }
}
