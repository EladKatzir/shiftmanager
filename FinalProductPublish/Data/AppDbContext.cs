using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using ShiftManager.Models;
using ShiftManager.Models.Annotations;
using ShiftManager.Models.Api;
using ShiftManager.Models.Navigation;
using ShiftManager.Models.Support;
using ShiftManager.Models.Telemetry;
using ShiftManager.Services;

namespace ShiftManager.Data;

public class AppDbContext : DbContext
{
    private readonly ITenantResolver? _tenantResolver;

    public AppDbContext(DbContextOptions<AppDbContext> options, ITenantResolver? tenantResolver = null)
        : base(options)
    {
        _tenantResolver = tenantResolver;
    }

    /// <summary>
    /// Whether this context was given a tenant resolver. OnModelCreating registers most of the tenant query
    /// filters only when it was (the two <c>if (_tenantResolver != null)</c> blocks); the CalendarDayNote filter
    /// is registered either way. The model therefore differs on this flag, so it is part of the model-cache
    /// key — see <see cref="AppDbContextModelCacheKeyFactory"/>.
    /// </summary>
    internal bool HasTenantResolver => _tenantResolver != null;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // EF's default model-cache key is the context type alone; this context builds a different model with
        // and without a tenant resolver, so the key must say which one it needs.
        //
        // Constraints of registering it here:
        // - OnConfiguring runs AFTER the options passed to the constructor are applied, so this replaces any
        //   IModelCacheKeyFactory replacement a caller (e.g. a test) put in those options.
        // - ReplaceService only works while EF builds its own internal service provider. If UseInternalServiceProvider
        //   is ever added, EF rejects this call ("A call was made to 'ReplaceService', but Entity Framework is not
        //   building its own internal service provider ..."); the replacement must then be registered in that provider.
        // - The base DbContext constructor resolves an internal service provider from the options AS PASSED (to set
        //   up the DbSet properties). If those options lack this registration, this call changes them and EF builds a
        //   second provider for the changed options (two per distinct options configuration; measured on EF 9.0.9),
        //   and they count toward EF's limit of 20, whose ManyServiceProvidersCreatedWarning throws by default.
        //   Program.cs therefore applies the same registration to the AddDbContext options, so production options
        //   already carry it and EF builds one provider. A direct `new AppDbContext(options)` without it costs two.
        AppDbContextModelCacheKeyFactory.Register(optionsBuilder);
    }

    public DbSet<Company> Companies => Set<Company>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<ShiftType> ShiftTypes => Set<ShiftType>();
    public DbSet<ShiftInstance> ShiftInstances => Set<ShiftInstance>();
    public DbSet<ShiftAssignment> ShiftAssignments => Set<ShiftAssignment>();
    public DbSet<TimeOffRequest> TimeOffRequests => Set<TimeOffRequest>();
    public DbSet<SwapRequest> SwapRequests => Set<SwapRequest>();
    public DbSet<UserNotification> UserNotifications => Set<UserNotification>();
    public DbSet<DailyNotificationPreference> DailyNotificationPreferences => Set<DailyNotificationPreference>();
    public DbSet<NotificationCategoryMute> NotificationCategoryMutes => Set<NotificationCategoryMute>();
    public DbSet<CalendarFeedToken> CalendarFeedTokens => Set<CalendarFeedToken>();
    public DbSet<OnDutyRoleSubscription> OnDutyRoleSubscriptions => Set<OnDutyRoleSubscription>();
    public DbSet<AppConfig> Configs => Set<AppConfig>();
    public DbSet<DirectorCompany> DirectorCompanies => Set<DirectorCompany>();
    public DbSet<CompanyMembership> CompanyMemberships => Set<CompanyMembership>();
    public DbSet<UserJoinRequest> UserJoinRequests => Set<UserJoinRequest>();
    public DbSet<RoleAssignmentAudit> RoleAssignmentAudits => Set<RoleAssignmentAudit>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ProfileChangeAudit> ProfileChangeAudits => Set<ProfileChangeAudit>();
    public DbSet<Chore> Chores => Set<Chore>();
    public DbSet<ChoreType> ChoreTypes => Set<ChoreType>();
    public DbSet<ChoreCategory> ChoreCategories => Set<ChoreCategory>();
    public DbSet<UserChoreCategory> UserChoreCategories => Set<UserChoreCategory>();
    public DbSet<EligibilityRule> EligibilityRules => Set<EligibilityRule>();
    public DbSet<UserChoreExemption> UserChoreExemptions => Set<UserChoreExemption>();
    public DbSet<ChoreTemplate> ChoreTemplates => Set<ChoreTemplate>();
    public DbSet<ShiftCapacityOverride> ShiftCapacityOverrides => Set<ShiftCapacityOverride>();
    public DbSet<UserDayNote> UserDayNotes => Set<UserDayNote>();
    public DbSet<CalendarTextEntry> CalendarTextEntries => Set<CalendarTextEntry>();
    public DbSet<CalendarDayNote> CalendarDayNotes => Set<CalendarDayNote>();

    // Calendar annotations (FND-02, 05 §4): Free Text and Cell Notes with revision history, the per-user mode preference
    // and annotation edits staged inside a Draft Mode session. NOT IBelongsToCompany and NO query filter: calendar-scoped,
    // cross-desk by design — isolation is the Project bound of the scope resolver. Everything on top of these tables sits
    // behind FF_CALENDAR_ANNOTATIONS; the tables themselves are inert while it is off.
    public DbSet<CalendarFreeText> CalendarFreeTexts => Set<CalendarFreeText>();
    public DbSet<CalendarFreeTextRevision> CalendarFreeTextRevisions => Set<CalendarFreeTextRevision>();
    public DbSet<CalendarCellNote> CalendarCellNotes => Set<CalendarCellNote>();
    public DbSet<CalendarCellNoteRevision> CalendarCellNoteRevisions => Set<CalendarCellNoteRevision>();
    public DbSet<UserCalendarModePreference> UserCalendarModePreferences => Set<UserCalendarModePreference>();
    public DbSet<DraftAnnotationChange> DraftAnnotationChanges => Set<DraftAnnotationChange>();

    // Sidebar hide rules (PT-19, R167): Owner-level settings that cover people of every desk. NOT IBelongsToCompany and NO query
    // filter, on purpose: a rule is global, and the sidebar of a person who looks at another desk must follow the same rules.
    // Only ever hide cosmetically; nothing here is read to authorize anything.
    public DbSet<SidebarHideRule> SidebarHideRules => Set<SidebarHideRule>();
    public DbSet<SidebarHideRuleItem> SidebarHideRuleItems => Set<SidebarHideRuleItem>();
    // PT-07: the shift types a desk hides from its own Shifts calendars ("Hide from my calendar"); tenant-filtered by the desk.
    public DbSet<DeskHiddenShiftType> DeskHiddenShiftTypes => Set<DeskHiddenShiftType>();
    public DbSet<TeamCalendar> TeamCalendars => Set<TeamCalendar>();
    public DbSet<TeamCalendarMember> TeamCalendarMembers => Set<TeamCalendarMember>();
    public DbSet<DeskTeamView> DeskTeamViews => Set<DeskTeamView>();
    public DbSet<EmailConfig> EmailConfigs => Set<EmailConfig>();
    public DbSet<EmailApiLog> EmailApiLogs => Set<EmailApiLog>();
    public DbSet<EmailTemplateCustomization> EmailTemplateCustomizations => Set<EmailTemplateCustomization>();
    public DbSet<GriffinConfig> GriffinConfigs => Set<GriffinConfig>();
    public DbSet<GriffinApiLog> GriffinApiLogs => Set<GriffinApiLog>();
    public DbSet<Feedback> Feedbacks => Set<Feedback>();
    public DbSet<HomeType> HomeTypes => Set<HomeType>();
    public DbSet<HomeTypeOverride> HomeTypeOverrides => Set<HomeTypeOverride>();
    public DbSet<MoleculeApprovalSettings> MoleculeApprovalSettings => Set<MoleculeApprovalSettings>();

    // Justice Analytics (2026-05-03): configurable per-(work-type, scope) workload targets
    // for the Analytics page. CompanyId nullable; tenant filter follows EmailConfig pattern.
    public DbSet<JusticeTarget> JusticeTargets => Set<JusticeTarget>();

    // Language Management (tenant-scoped)
    public DbSet<CompanyLanguageSettings> CompanyLanguageSettings => Set<CompanyLanguageSettings>();
    public DbSet<CompanyLocalizationOverride> CompanyLocalizationOverrides => Set<CompanyLocalizationOverride>();

    // Ops Console Scheduler: Programs and Master Programs (tenant-scoped)
    public DbSet<ShiftProgram> ShiftPrograms => Set<ShiftProgram>();
    public DbSet<ProgramDay> ProgramDays => Set<ProgramDay>();
    public DbSet<MasterProgram> MasterPrograms => Set<MasterProgram>();
    public DbSet<MasterProgramItem> MasterProgramItems => Set<MasterProgramItem>();

    // Public/Global Tables (no CompanyId, visible across all tenancies)
    public DbSet<OnDuty> OnDuties => Set<OnDuty>();
    public DbSet<UserOnDutyPool> UserOnDutyPools => Set<UserOnDutyPool>();
    public DbSet<OnDutyTypeConfig> OnDutyTypeConfigs => Set<OnDutyTypeConfig>();

    // Store Hours & Quick Info Widget (area-scoped / molecule-scoped, no tenant filter)
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<StoreHoursEntry> StoreHoursEntries => Set<StoreHoursEntry>();
    public DbSet<QuickInfoConfig> QuickInfoConfigs => Set<QuickInfoConfig>();

    // API Sidecar Tables (tenant-scoped via query filters + IBelongsToCompany)
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<ApiKeyRequest> ApiKeyRequests => Set<ApiKeyRequest>();
    public DbSet<ApiRequestLog> ApiRequestLogs => Set<ApiRequestLog>();

    // ✅ PHASE 19: Game leaderboard scores (tenant-scoped)
    public DbSet<GameScore> GameScores => Set<GameScore>();

    // ========================================
    // v3.0 Organizational Hierarchy Entities
    // ========================================

    // Hierarchy (Project → Area → Molecule → Company/Department → User)
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<Area> Areas => Set<Area>();
    public DbSet<AreaCalendarPalette> AreaCalendarPalettes => Set<AreaCalendarPalette>();
    public DbSet<Molecule> Molecules => Set<Molecule>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<JobType> JobTypes => Set<JobType>();

    // Shift Groupings (Company + JobType combinations for shift scheduling)
    public DbSet<ShiftGrouping> ShiftGroupings => Set<ShiftGrouping>();
    public DbSet<ShiftGroupingCompany> ShiftGroupingCompanies => Set<ShiftGroupingCompany>();
    public DbSet<ShiftGroupingJobType> ShiftGroupingJobTypes => Set<ShiftGroupingJobType>();

    // Shift Categories (molecule-scoped functional grouping of shift elements + per-user membership)
    public DbSet<ShiftCategory> ShiftCategories => Set<ShiftCategory>();
    public DbSet<UserShiftCategory> UserShiftCategories => Set<UserShiftCategory>();

    // Shift Tabs / לשונית (molecule-scoped sub-calendars: shift-type partition + company roster + per-user last-tab)
    public DbSet<ShiftTab> ShiftTabs => Set<ShiftTab>();
    public DbSet<ShiftTabCompany> ShiftTabCompanies => Set<ShiftTabCompany>();
    public DbSet<ShiftTabShiftType> ShiftTabShiftTypes => Set<ShiftTabShiftType>();
    public DbSet<ShiftTabGroup> ShiftTabGroups => Set<ShiftTabGroup>();
    public DbSet<ShiftTabCategory> ShiftTabCategories => Set<ShiftTabCategory>();
    public DbSet<UserShiftTabPreference> UserShiftTabPreferences => Set<UserShiftTabPreference>();

    // Draft Mode (per-assigner sandbox over a scope+week of a calendar surface — shifts/chores/on-call)
    public DbSet<DraftSession> DraftSessions => Set<DraftSession>();
    public DbSet<DraftCell> DraftCells => Set<DraftCell>();
    public DbSet<DraftChoreCell> DraftChoreCells => Set<DraftChoreCell>();
    public DbSet<DraftDutyCell> DraftDutyCells => Set<DraftDutyCell>();

    // Grant System (135 built-in grants as of 2026-05-23, 12 role templates)
    public DbSet<GrantType> GrantTypes => Set<GrantType>();
    public DbSet<Grant> Grants => Set<Grant>();
    public DbSet<RoleTemplate> RoleTemplates => Set<RoleTemplate>();
    public DbSet<RoleTemplateGrant> RoleTemplateGrants => Set<RoleTemplateGrant>();
    public DbSet<RoleTemplateGrantExclusion> RoleTemplateGrantExclusions => Set<RoleTemplateGrantExclusion>();
    public DbSet<UserRoleAssignment> UserRoleAssignments => Set<UserRoleAssignment>();
    public DbSet<RoleTemplateJobTypeLabel> RoleTemplateJobTypeLabels => Set<RoleTemplateJobTypeLabel>();

    // Settings Hierarchy (Area → Molecule → Company cascade)
    public DbSet<AreaSettings> AreaSettings => Set<AreaSettings>();
    public DbSet<MoleculeSettings> MoleculeSettings => Set<MoleculeSettings>();
    public DbSet<CompanySettings> CompanySettings => Set<CompanySettings>();

    // Circle/Friends System (cross-molecule visibility)
    public DbSet<UserFriendship> UserFriendships => Set<UserFriendship>();

    // Smart Task System (onboarding tasks)
    public DbSet<SetupTask> SetupTasks => Set<SetupTask>();

    // Feature Flags (UI Overhaul)
    public DbSet<FeatureFlag> FeatureFlags => Set<FeatureFlag>();

    // ========================================
    // Client Telemetry (B-019, B-020, B-021)
    // Local observability for air-gapped environments
    // ========================================
    public DbSet<ClientAnalyticsEvent> ClientAnalyticsEvents => Set<ClientAnalyticsEvent>();
    public DbSet<ClientError> ClientErrors => Set<ClientError>();
    public DbSet<PerformanceMetric> PerformanceMetrics => Set<PerformanceMetric>();

    // ========================================
    // Duty Rotation System (global tables)
    // ========================================
    public DbSet<DutyRotation> DutyRotations => Set<DutyRotation>();
    public DbSet<DutyRotationEntry> DutyRotationEntries => Set<DutyRotationEntry>();
    public DbSet<DutyRotationLog> DutyRotationLogs => Set<DutyRotationLog>();

    // ========================================
    // Announcements Feed (tenant-scoped)
    // ========================================
    public DbSet<Announcement> Announcements => Set<Announcement>();

    // ========================================
    // Vacation Approval Rules (tenant-scoped)
    // ========================================
    public DbSet<VacationApprovalRule> VacationApprovalRules => Set<VacationApprovalRule>();

    // ========================================
    // Distribution Lists (molecule-scoped, shared user groups for calendar organization)
    // ========================================
    public DbSet<DistributionList> DistributionLists => Set<DistributionList>();
    public DbSet<DistributionListMember> DistributionListMembers => Set<DistributionListMember>();

    // Per-user calendar row/category ordering preferences (NOT tenant-scoped — personal UI preference)
    public DbSet<UserCalendarRowOrder> UserCalendarRowOrders => Set<UserCalendarRowOrder>();

    // Per-user calendar column widths (NOT tenant-scoped — personal UI preference)
    public DbSet<UserCalendarColumnWidth> UserCalendarColumnWidths => Set<UserCalendarColumnWidth>();

    // Per-user "Who is on Shift" dashboard monitored shift selections (NOT tenant-scoped — personal UI preference)
    public DbSet<UserMonitoredShift> UserMonitoredShifts => Set<UserMonitoredShift>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var dateConverter = new ValueConverter<DateOnly, string>(
            v => v.ToString("yyyy-MM-dd"),
            v => SafeParseDateOnly(v));

        var timeConverter = new ValueConverter<TimeOnly, string>(
            v => v.ToString("HH:mm"),
            v => SafeParseTimeOnly(v));

        modelBuilder.Entity<ShiftType>()
            .Property(p => p.Start).HasConversion(timeConverter);
        modelBuilder.Entity<ShiftType>()
            .Property(p => p.End).HasConversion(timeConverter);

        modelBuilder.Entity<ShiftInstance>()
            .Property(p => p.WorkDate).HasConversion(dateConverter);

        modelBuilder.Entity<TimeOffRequest>()
            .Property(p => p.StartDate).HasConversion(dateConverter);
        modelBuilder.Entity<TimeOffRequest>()
            .Property(p => p.EndDate).HasConversion(dateConverter);

        // Profile Enhancements: AppUser DateOnly fields
        modelBuilder.Entity<AppUser>()
            .Property(p => p.DateOfBirth).HasConversion(dateConverter);
        modelBuilder.Entity<AppUser>()
            .Property(p => p.HireDate).HasConversion(dateConverter);

        // Chore timed assignments (SP1b: guard duty 10:00-14:00)
        modelBuilder.Entity<Chore>()
            .Property(p => p.StartTime).HasConversion(timeConverter);
        modelBuilder.Entity<Chore>()
            .Property(p => p.EndTime).HasConversion(timeConverter);

        // Phase 6: DailyNotificationPreference TimeOnly field
        modelBuilder.Entity<DailyNotificationPreference>()
            .Property(p => p.PreferredTime).HasConversion(timeConverter);

        modelBuilder.Entity<ShiftInstance>()
            .Property(p => p.Concurrency).IsConcurrencyToken();

        // CRITICAL: Add composite index for ShiftInstance date range queries
        // This index is used by ALL calendar views, dashboards, and reports
        modelBuilder.Entity<ShiftInstance>()
            .HasIndex(si => new { si.CompanyId, si.WorkDate });

        // Ops Console Scheduler: ShiftInstance relationship to ShiftProgram
        modelBuilder.Entity<ShiftInstance>()
            .HasOne(si => si.OriginalProgram)
            .WithMany()
            .HasForeignKey(si => si.OriginalProgramId)
            .OnDelete(DeleteBehavior.SetNull)
            .IsRequired(false);

        // Ops Console Scheduler: ShiftProgram indexes
        modelBuilder.Entity<ShiftProgram>()
            .HasIndex(p => new { p.CompanyId, p.ShiftTypeId });

        modelBuilder.Entity<ShiftProgram>()
            .HasIndex(p => new { p.CompanyId, p.IsActive });

        // Ops Console Scheduler: ProgramDay unique constraint (one entry per Program per DayOfWeek)
        modelBuilder.Entity<ProgramDay>()
            .HasIndex(pd => new { pd.ProgramId, pd.DayOfWeek })
            .IsUnique();

        // Ops Console Scheduler: MasterProgram index
        modelBuilder.Entity<MasterProgram>()
            .HasIndex(mp => new { mp.CompanyId, mp.IsActive });

        // Ops Console Scheduler: MasterProgramItem indexes
        modelBuilder.Entity<MasterProgramItem>()
            .HasIndex(mpi => new { mpi.MasterProgramId, mpi.ProgramId })
            .IsUnique();

        modelBuilder.Entity<MasterProgramItem>()
            .HasIndex(mpi => new { mpi.MasterProgramId, mpi.SortOrder });

        // Multitenancy Phase 1: Add unique index on Company.Slug for routing
        modelBuilder.Entity<Company>()
            .HasIndex(c => c.Slug).IsUnique();

        modelBuilder.Entity<AppUser>()
            .HasIndex(u => u.Email).IsUnique();

        // ShiftType indexes for scope-based queries
        modelBuilder.Entity<ShiftType>()
            .HasIndex(s => new { s.CompanyId, s.Key })
            .HasFilter("CompanyId IS NOT NULL");

        // Prevent duplicate ShiftType Keys within the same molecule+jobType scope
        modelBuilder.Entity<ShiftType>()
            .HasIndex(s => new { s.MoleculeId, s.JobTypeId, s.Key })
            .IsUnique()
            .HasFilter("MoleculeId IS NOT NULL");

        // Scope-based lookup indexes
        modelBuilder.Entity<ShiftType>()
            .HasIndex(s => new { s.Scope, s.MoleculeId });
        modelBuilder.Entity<ShiftType>()
            .HasIndex(s => new { s.Scope, s.AreaId });

        // CHECK constraints: scope consistency
        modelBuilder.Entity<ShiftType>()
            .ToTable(t =>
            {
                t.HasCheckConstraint("CK_ShiftType_Company_Scope", "Scope != 0 OR CompanyId IS NOT NULL");
                t.HasCheckConstraint("CK_ShiftType_Area_Scope", "Scope != 2 OR AreaId IS NOT NULL");
                t.HasCheckConstraint("CK_ShiftType_Molecule_Scope", "Scope != 1 OR MoleculeId IS NOT NULL");
            });

        // Multitenancy Phase 1: Update ShiftAssignment index to include CompanyId
        modelBuilder.Entity<ShiftAssignment>()
            .HasIndex(a => new { a.CompanyId, a.ShiftInstanceId, a.UserId }).IsUnique();

        // HOME Unification: Link shifts to their source TimeOffRequest
        modelBuilder.Entity<ShiftAssignment>()
            .HasOne(sa => sa.SourceTimeOffRequest)
            .WithMany()
            .HasForeignKey(sa => sa.SourceTimeOffRequestId)
            .OnDelete(DeleteBehavior.SetNull);

        // Trainee shadowing: the real FK column is TraineeUserId, NOT the EF-conventional "TraineeId".
        // Without this explicit mapping EF bound the Trainee navigation to an auto-created shadow
        // "TraineeId" FK that the code never writes, so Include(sa => sa.Trainee) always resolved to
        // null and the trainee's name never rendered on the calendar. Optional FK → ClientSetNull
        // (NO ACTION), matching the UserId relationship.
        modelBuilder.Entity<ShiftAssignment>()
            .HasOne(sa => sa.Trainee)
            .WithMany()
            .HasForeignKey(sa => sa.TraineeUserId);

        // Home rotation sync: finds a rotation's generated rows per user without a table scan
        modelBuilder.Entity<ShiftAssignment>()
            .HasIndex(sa => new { sa.GeneratedByHomeTypeId, sa.UserId });

        modelBuilder.Entity<ShiftAssignment>()
            .HasIndex(sa => sa.SourceTimeOffRequestId)
            .HasDatabaseName("IX_ShiftAssignments_SourceTimeOffRequestId")
            .HasFilter("[SourceTimeOffRequestId] IS NOT NULL");

        // Multitenancy Phase 1: Add composite index for TimeOffRequests
        modelBuilder.Entity<TimeOffRequest>()
            .HasIndex(t => new { t.CompanyId, t.UserId, t.StartDate });

        // Multi-company leave fan-out: filtered index on LeaveGroupId. The cascade
        // approve/decline/cancel paths query WHERE LeaveGroupId = ?; this index keeps that
        // lookup fast while excluding the overwhelming majority of rows (single-company
        // leaves where LeaveGroupId IS NULL).
        modelBuilder.Entity<TimeOffRequest>()
            .HasIndex(t => t.LeaveGroupId)
            .HasFilter("\"LeaveGroupId\" IS NOT NULL");

        // HOME unification: per-molecule approval settings
        modelBuilder.Entity<MoleculeApprovalSettings>(b => {
            b.HasOne(m => m.Molecule)
                .WithMany()
                .HasForeignKey(m => m.MoleculeId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(m => m.UpdatedBy)
                .WithMany()
                .HasForeignKey(m => m.UpdatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(m => m.MoleculeId).IsUnique();
        });

        // HOME unification: dual-approval actor tracking
        modelBuilder.Entity<TimeOffRequest>()
            .HasOne(t => t.FirstApprovalActor)
            .WithMany()
            .HasForeignKey(t => t.FirstApprovalActorId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<TimeOffRequest>()
            .HasOne(t => t.SecondApprovalActor)
            .WithMany()
            .HasForeignKey(t => t.SecondApprovalActorId)
            .OnDelete(DeleteBehavior.SetNull);

        // Multitenancy Phase 1: Add composite index for SwapRequests
        modelBuilder.Entity<SwapRequest>()
            .HasIndex(s => new { s.CompanyId, s.Status, s.CreatedAt });

        // Multitenancy Phase 1: Update UserNotification index to include CompanyId
        modelBuilder.Entity<UserNotification>()
            .HasIndex(n => new { n.CompanyId, n.UserId, n.CreatedAt });

        // Phase 6: DailyNotificationPreference - one preference per user
        modelBuilder.Entity<DailyNotificationPreference>()
            .HasIndex(p => new { p.CompanyId, p.UserId })
            .IsUnique()
            .HasFilter("IsActive = 1"); // Unique only for active records

        // Notifications overhaul Phase 2: one mute row per (user, category)
        modelBuilder.Entity<NotificationCategoryMute>()
            .HasIndex(m => new { m.CompanyId, m.UserId, m.Category })
            .IsUnique();

        // Notifications overhaul Phase 4: feed token globally unique; one per user
        modelBuilder.Entity<CalendarFeedToken>()
            .HasIndex(t => t.Token)
            .IsUnique();
        modelBuilder.Entity<CalendarFeedToken>()
            .HasIndex(t => new { t.CompanyId, t.UserId })
            .IsUnique();

        // OnDutyRoleSubscription - unique subscription per user per role type
        modelBuilder.Entity<OnDutyRoleSubscription>()
            .HasIndex(s => new { s.CompanyId, s.UserId, s.OnDutyTypeValue })
            .IsUnique()
            .HasFilter("IsActive = 1");

        // Director role: Configure DirectorCompany mappings
        modelBuilder.Entity<DirectorCompany>()
            .HasIndex(dc => new { dc.UserId, dc.CompanyId })
            .IsUnique()
            .HasFilter("IsDeleted = 0"); // Unique only for active records

        modelBuilder.Entity<DirectorCompany>()
            .HasIndex(dc => dc.CompanyId); // For querying directors of a company

        modelBuilder.Entity<DirectorCompany>()
            .HasIndex(dc => dc.UserId); // For querying companies of a director

        // Configure DirectorCompany relationships as optional to avoid EF10622 warning
        // Since AppUser has a global query filter and DirectorCompany is cross-tenant,
        // we mark navigations as optional to acknowledge they might be filtered
        modelBuilder.Entity<DirectorCompany>()
            .HasOne(dc => dc.User)
            .WithMany()
            .HasForeignKey(dc => dc.UserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation is optional due to query filters

        modelBuilder.Entity<DirectorCompany>()
            .HasOne(dc => dc.Company)
            .WithMany()
            .HasForeignKey(dc => dc.CompanyId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation is optional due to query filters

        modelBuilder.Entity<DirectorCompany>()
            .HasOne(dc => dc.GrantedByUser)
            .WithMany()
            .HasForeignKey(dc => dc.GrantedBy)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation is optional due to query filters

        // Multi-company membership: a user ↔ company join table.
        // Mirrors DirectorCompany — NOT IBelongsToCompany, so NO tenant query filter
        // (must be readable before an active tenant is chosen). Queried by UserId with
        // IgnoreQueryFilters. (UserId, CompanyId) unique among non-deleted rows.
        modelBuilder.Entity<CompanyMembership>()
            .HasIndex(cm => new { cm.UserId, cm.CompanyId })
            .IsUnique()
            .HasFilter("IsDeleted = 0");

        modelBuilder.Entity<CompanyMembership>()
            .HasIndex(cm => cm.UserId); // companies of a user

        modelBuilder.Entity<CompanyMembership>()
            .HasIndex(cm => cm.CompanyId); // members of a company

        modelBuilder.Entity<CompanyMembership>()
            .HasOne(cm => cm.User)
            .WithMany()
            .HasForeignKey(cm => cm.UserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation optional due to AppUser query filter

        modelBuilder.Entity<CompanyMembership>()
            .HasOne(cm => cm.Company)
            .WithMany()
            .HasForeignKey(cm => cm.CompanyId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation optional, mirroring the other cross-tenant navs

        modelBuilder.Entity<CompanyMembership>()
            .HasOne(cm => cm.RoleTemplate)
            .WithMany()
            .HasForeignKey(cm => cm.RoleTemplateId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // Configure UserJoinRequest
        modelBuilder.Entity<UserJoinRequest>()
            .HasIndex(jr => new { jr.Email, jr.CompanyId, jr.Status });

        modelBuilder.Entity<UserJoinRequest>()
            .HasIndex(jr => new { jr.CompanyId, jr.Status, jr.CreatedAt });

        modelBuilder.Entity<UserJoinRequest>()
            .HasOne(jr => jr.Company)
            .WithMany()
            .HasForeignKey(jr => jr.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<UserJoinRequest>()
            .HasOne(jr => jr.ReviewedByUser)
            .WithMany()
            .HasForeignKey(jr => jr.ReviewedBy)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<UserJoinRequest>()
            .HasOne(jr => jr.CreatedUser)
            .WithMany()
            .HasForeignKey(jr => jr.CreatedUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<UserJoinRequest>()
            .HasOne(jr => jr.JobType)
            .WithMany()
            .HasForeignKey(jr => jr.JobTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<UserJoinRequest>()
            .HasOne(jr => jr.Department)
            .WithMany()
            .HasForeignKey(jr => jr.DepartmentId)
            .OnDelete(DeleteBehavior.Restrict);

        // Configure RoleAssignmentAudit
        modelBuilder.Entity<RoleAssignmentAudit>()
            .HasIndex(ra => new { ra.CompanyId, ra.TargetUserId, ra.Timestamp });

        modelBuilder.Entity<RoleAssignmentAudit>()
            .HasIndex(ra => new { ra.ChangedBy, ra.Timestamp });

        // Configure AuditLog
        modelBuilder.Entity<AuditLog>()
            .HasIndex(a => new { a.CompanyId, a.Timestamp });

        modelBuilder.Entity<AuditLog>()
            .HasIndex(a => new { a.CompanyId, a.UserId, a.Timestamp });

        modelBuilder.Entity<AuditLog>()
            .HasIndex(a => new { a.CompanyId, a.Action });

        // PT-22: "what happened to this person" (structured subject) and "what happened to this entity" (the history popover).
        modelBuilder.Entity<AuditLog>()
            .HasIndex(a => new { a.CompanyId, a.SubjectUserId, a.Timestamp });

        modelBuilder.Entity<AuditLog>()
            .HasIndex(a => new { a.CompanyId, a.EntityType, a.EntityId });

        modelBuilder.Entity<AuditLog>()
            .HasOne(a => a.User)
            .WithMany()
            .HasForeignKey(a => a.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<AuditLog>()
            .HasOne(a => a.Company)
            .WithMany()
            .HasForeignKey(a => a.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        // Configure ProfileChangeAudit
        modelBuilder.Entity<ProfileChangeAudit>()
            .HasIndex(pca => new { pca.CompanyId, pca.TargetUserId, pca.Timestamp });

        modelBuilder.Entity<ProfileChangeAudit>()
            .HasIndex(pca => new { pca.CompanyId, pca.ChangedBy, pca.Timestamp });

        modelBuilder.Entity<ProfileChangeAudit>()
            .HasOne(pca => pca.TargetUser)
            .WithMany()
            .HasForeignKey(pca => pca.TargetUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ProfileChangeAudit>()
            .HasOne(pca => pca.ChangedByUser)
            .WithMany()
            .HasForeignKey(pca => pca.ChangedBy)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ProfileChangeAudit>()
            .HasOne(pca => pca.Company)
            .WithMany()
            .HasForeignKey(pca => pca.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        // Configure Chore
        modelBuilder.Entity<Chore>()
            .Property(c => c.Date).HasConversion(dateConverter);

        // Composite index for querying chores by company, user, and date
        modelBuilder.Entity<Chore>()
            .HasIndex(c => new { c.CompanyId, c.UserId, c.Date });

        // Index for querying by company and date
        modelBuilder.Entity<Chore>()
            .HasIndex(c => new { c.CompanyId, c.Date });

        // Configure relationships
        modelBuilder.Entity<Chore>()
            .HasOne(c => c.User)
            .WithMany()
            .HasForeignKey(c => c.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Chore>()
            .HasOne(c => c.Creator)
            .WithMany()
            .HasForeignKey(c => c.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Chore>()
            .HasOne(c => c.Canceler)
            .WithMany()
            .HasForeignKey(c => c.CanceledBy)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Chore>()
            .HasOne(c => c.Company)
            .WithMany()
            .HasForeignKey(c => c.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Chore>()
            .HasOne(c => c.Molecule)
            .WithMany()
            .HasForeignKey(c => c.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict);

        // Chore → ChoreType relationship (for calendar categorization)
        modelBuilder.Entity<Chore>()
            .HasOne(c => c.ChoreType)
            .WithMany(ct => ct.Chores)
            .HasForeignKey(c => c.ChoreTypeId)
            .OnDelete(DeleteBehavior.SetNull);

        // Index for molecule-scoped chore queries
        modelBuilder.Entity<Chore>()
            .HasIndex(c => new { c.MoleculeId, c.Date });

        // Configure ChoreType (Excel Calendars feature)
        modelBuilder.Entity<ChoreType>(entity =>
        {
            entity.HasKey(e => e.Id);
            // SECURITY FIX: Use WithMany(m => m.ChoreTypes) to prevent shadow FK MoleculeId1
            entity.HasOne(e => e.Molecule)
                .WithMany(m => m.ChoreTypes)
                .HasForeignKey(e => e.MoleculeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CreatedByUser)
                .WithMany()
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new { e.MoleculeId, e.Name }).IsUnique();
        });

        // ===== Chore↔ShiftType parity (Phase 1 foundation) =====
        // ChoreCategory: molecule-scoped, NOT tenant-filtered (mirrors ShiftCategory).
        modelBuilder.Entity<ChoreCategory>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Molecule)
                .WithMany()
                .HasForeignKey(e => e.MoleculeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new { e.MoleculeId, e.Name }).IsUnique();
        });

        // ChoreType → ChoreCategory: nullable (uncategorized allowed), SetNull on category delete
        // (mirrors ShiftType.CategoryId). WithMany(cc => cc.ChoreTypes) prevents a shadow FK.
        modelBuilder.Entity<ChoreType>()
            .HasOne(ct => ct.ChoreCategory)
            .WithMany(cc => cc.ChoreTypes)
            .HasForeignKey(ct => ct.ChoreCategoryId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<ChoreType>()
            .HasIndex(ct => ct.ChoreCategoryId);

        // UserChoreCategory: N:N user↔category, unique per pair (mirrors UserShiftCategory).
        modelBuilder.Entity<UserChoreCategory>()
            .HasIndex(ucc => new { ucc.UserId, ucc.ChoreCategoryId }).IsUnique();
        modelBuilder.Entity<UserChoreCategory>()
            .HasOne(ucc => ucc.User).WithMany(u => u.ChoreCategories)
            .HasForeignKey(ucc => ucc.UserId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<UserChoreCategory>()
            .HasOne(ucc => ucc.ChoreCategory).WithMany(cc => cc.Members)
            .HasForeignKey(ucc => ucc.ChoreCategoryId).OnDelete(DeleteBehavior.Cascade);

        // EligibilityRule: chore-scoped (per ChoreType), no tenant filter; several rules per type.
        modelBuilder.Entity<EligibilityRule>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ChoreTypeId);
            entity.HasOne(e => e.ChoreType).WithMany()
                .HasForeignKey(e => e.ChoreTypeId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Creator).WithMany()
                .HasForeignKey(e => e.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        });

        // UserChoreExemption: per-person waiver, unique per (user, type).
        modelBuilder.Entity<UserChoreExemption>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.UserId, e.ChoreTypeId }).IsUnique();
            entity.HasOne(e => e.User).WithMany(u => u.ChoreExemptions)
                .HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.ChoreType).WithMany()
                .HasForeignKey(e => e.ChoreTypeId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Creator).WithMany()
                .HasForeignKey(e => e.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        });

        // ChoreTemplate: molecule-scoped reusable definition; TimeOnly props need the converter.
        modelBuilder.Entity<ChoreTemplate>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.MoleculeId, e.IsActive });
            entity.Property(e => e.StartTime).HasConversion(timeConverter);
            entity.Property(e => e.EndTime).HasConversion(timeConverter);
            entity.HasOne(e => e.Molecule).WithMany()
                .HasForeignKey(e => e.MoleculeId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ChoreType).WithMany()
                .HasForeignKey(e => e.ChoreTypeId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Creator).WithMany()
                .HasForeignKey(e => e.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        });

        // Configure ShiftCapacityOverride (Excel Calendars feature)
        modelBuilder.Entity<ShiftCapacityOverride>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Date).HasConversion(dateConverter);
            entity.HasIndex(e => new { e.ShiftTypeId, e.MoleculeId, e.JobTypeId, e.Date }).IsUnique();
            entity.HasOne(e => e.ShiftType).WithMany().HasForeignKey(e => e.ShiftTypeId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Molecule).WithMany().HasForeignKey(e => e.MoleculeId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.JobType).WithMany().HasForeignKey(e => e.JobTypeId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        // Configure UserDayNote (Excel Calendars feature)
        modelBuilder.Entity<UserDayNote>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.UserId, e.Date, e.CompanyId }).IsUnique();
            entity.Property(e => e.Note).HasMaxLength(500);
            entity.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Company).WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        // Configure CalendarTextEntry (unified: Quick Entry text items + Overview notes)
        modelBuilder.Entity<CalendarTextEntry>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.UserId, e.Date }); // NOT unique — multiple entries per cell (QuickEntry allows multiples; OverviewNote uniqueness enforced at service level)
            entity.HasIndex(e => e.CompanyId); // Query filter performance
            entity.Property(e => e.Text).HasMaxLength(500);
            entity.Property(e => e.EntryType).HasDefaultValue(CalendarTextEntryType.QuickEntry);
            entity.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Company).WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        // Configure CalendarDayNote (day-scoped free-text notes — keyed to the CALENDAR triple
        // (MoleculeId, JobTypeId, TabId), MANY per day, always inserted and deleted by id)
        modelBuilder.Entity<CalendarDayNote>(entity =>
        {
            entity.HasKey(e => e.Id);
            // MANY notes per day per calendar, so deliberately NOT unique — a note is one person's
            // contribution, never silently overwritten by the next writer.
            //
            // Column order is measured, not guessed. The read has two shapes: a real tab filters on
            // TabId, the "All" view does not — and All is the DEFAULT view, so it is the hot path.
            // With TabId third, EXPLAIN QUERY PLAN shows the All query seeking only on the two
            // equality columns and then scanning every tab/date entry in the (molecule, jobType)
            // group, because the Date range becomes unusable. TabId is both the least selective
            // column AND the one the hot branch never filters on, so it goes last; the tab branch
            // loses nothing because TabId stays index-resident.
            entity.HasIndex(e => new { e.MoleculeId, e.JobTypeId, e.Date, e.TabId });
            entity.HasIndex(e => e.CompanyId);
            entity.Property(e => e.Text).HasMaxLength(500);
            entity.HasOne(e => e.Company).WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.Restrict);
            // Cascade: a molecule can only be deleted once it has no desks, and a note belongs to that
            // molecule's calendar — which no longer exists. Restrict would make that delete throw.
            entity.HasOne<Molecule>().WithMany().HasForeignKey(e => e.MoleculeId).OnDelete(DeleteBehavior.Cascade);
            // SetNull, mirroring UpdatedByUser below. This was Restrict, and because CalendarDayNotes
            // is cleaned up nowhere in Admin/Users — not even in its exhaustive force-delete block —
            // deleting any user who had ever written a day note failed outright with a FOREIGN KEY
            // error. Reassigning authorship to the deleting admin (the UserDayNotes pattern) would be
            // wrong here: authorship is also a DELETE PERMISSION, so reassignment would hand rights
            // over a departed colleague's note to whoever ran the deletion, and the hover attribution
            // would start naming the admin as the author. A null author instead fails the ownership
            // check and falls through to the assignment grant, which is the correct outcome: nobody
            // owns an orphaned note.
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            // SetNull: deleting the last editor just drops the "edited by" attribution; it must not add
            // a new reason for a user delete to fail.
            entity.HasOne(e => e.UpdatedByUser).WithMany().HasForeignKey(e => e.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
            // Restrict, NOT SetNull — and the difference matters. JobTypeId == null already MEANS
            // "Tech calendar", so nulling a note would not hide it; it would RELOCATE the note onto a
            // calendar it was never written for. Cascade would silently delete user-typed text when an
            // admin removes a job type. Restrict matches every other JobType FK in this model; the
            // companion pre-check lives in Pages/Admin/Organization/JobTypes.
            entity.HasOne(e => e.JobType).WithMany().HasForeignKey(e => e.JobTypeId).OnDelete(DeleteBehavior.Restrict);
            // SetNull: tab deletion is a HARD delete (ShiftTabService removes the row), so Cascade
            // would destroy user text. SetNull drops the note into the All bucket — safe now that
            // uniqueness is gone, and it strictly NARROWS visibility (before: All + tab T; after: All
            // only), so no audience is gained. Mirrors UserShiftTabPreference.TabId.
            entity.HasOne(e => e.Tab).WithMany().HasForeignKey(e => e.TabId).OnDelete(DeleteBehavior.SetNull);
        });
        // Defense-in-depth tenant filter (production). Service methods use IgnoreQueryFilters + explicit
        // companyId, so this is never invoked in unit tests where _tenantResolver is null.
        modelBuilder.Entity<CalendarDayNote>()
            .HasQueryFilter(e => e.CompanyId == _tenantResolver!.GetCurrentTenantId());

        // ========================================
        // Calendar annotations (FND-02, 05 §4) — Free Text, Cell Notes, revisions, mode preference, draft staging.
        // NO query filter and not IBelongsToCompany, unlike CalendarDayNote above: an annotation belongs to a CALENDAR and
        // is read by everyone who can open it, from whichever desk (reads key on the non-null ScopeKey). The Project bound
        // of the scope resolver is the isolation, applied before any read.
        //
        // Foreign-key rule of thumb, decided in 05 §4: nothing here may add a new reason for a delete elsewhere to fail, and
        // nothing may silently destroy text.
        //   - typed scope columns (molecule, job type, area, desk, shift type, tab) -> SetNull: identity is the ScopeKey /
        //     TargetId, so a vanished parent leaves the text intact and unreachable, and nulling relocates nothing;
        //   - SubjectUser -> Cascade: person data (PDR-12), and a hard-deleted user's staged rows go with them;
        //   - author / editor / creator / deleter -> SetNull: authorship is a permission, so it is never reassigned
        //     (the rationale of the CalendarDayNote.CreatedByUser mapping above);
        //   - revisions -> Cascade from their row; ViaDraftSession -> SetNull (provenance only).
        // ========================================
        modelBuilder.Entity<CalendarFreeText>(entity =>
        {
            entity.HasKey(e => e.Id);
            // One Free Text per anchor. All four columns are NOT NULL (TargetId 0 for a header), so SQLite's NULL-distinct
            // unique indexes cannot let a duplicate through (compare CalendarDayNoteService's filtered variants).
            entity.HasIndex(e => new { e.ScopeKey, e.AnchorKind, e.Date, e.TargetId }).IsUnique();
            // One range read returns the calendar level and every tab level of a calendar.
            entity.HasIndex(e => new { e.CalendarKey, e.Date });
            entity.HasOne(e => e.Tab).WithMany().HasForeignKey(e => e.TabId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Molecule).WithMany().HasForeignKey(e => e.MoleculeId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.JobType).WithMany().HasForeignKey(e => e.JobTypeId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Area).WithMany().HasForeignKey(e => e.AreaId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.DeskCompany).WithMany().HasForeignKey(e => e.DeskCompanyId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.ShiftType).WithMany().HasForeignKey(e => e.ShiftTypeId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.SubjectUser).WithMany().HasForeignKey(e => e.SubjectUserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.CreatedByUser).WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.UpdatedByUser).WithMany().HasForeignKey(e => e.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CalendarFreeTextRevision>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.FreeTextId, e.Version }).IsUnique();
            entity.HasOne(e => e.FreeText).WithMany(f => f.Revisions).HasForeignKey(e => e.FreeTextId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.EditorUser).WithMany().HasForeignKey(e => e.EditorUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.ViaDraftSession).WithMany().HasForeignKey(e => e.ViaDraftSessionId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CalendarCellNote>(entity =>
        {
            entity.HasKey(e => e.Id);
            // MANY notes per anchor, so the anchor index is deliberately NOT unique (a note is one person's contribution).
            entity.HasIndex(e => new { e.CalendarKey, e.Date });
            entity.HasIndex(e => new { e.ScopeKey, e.AnchorKind, e.Date, e.TargetId });
            entity.HasOne(e => e.Tab).WithMany().HasForeignKey(e => e.TabId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Molecule).WithMany().HasForeignKey(e => e.MoleculeId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.JobType).WithMany().HasForeignKey(e => e.JobTypeId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Area).WithMany().HasForeignKey(e => e.AreaId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.DeskCompany).WithMany().HasForeignKey(e => e.DeskCompanyId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.ShiftType).WithMany().HasForeignKey(e => e.ShiftTypeId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.SubjectUser).WithMany().HasForeignKey(e => e.SubjectUserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.AuthorUser).WithMany().HasForeignKey(e => e.AuthorUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.DeletedByUser).WithMany().HasForeignKey(e => e.DeletedByUserId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CalendarCellNoteRevision>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.CellNoteId, e.Version });
            entity.HasOne(e => e.CellNote).WithMany(n => n.Revisions).HasForeignKey(e => e.CellNoteId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.EditorUser).WithMany().HasForeignKey(e => e.EditorUserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.ViaDraftSession).WithMany().HasForeignKey(e => e.ViaDraftSessionId).OnDelete(DeleteBehavior.SetNull);
        });

        // Per-user preference, NOT company-scoped (like UserCalendarColumnWidth) — but with a real foreign key, so a hard
        // delete of the user takes their preferences with them instead of leaving orphans.
        modelBuilder.Entity<UserCalendarModePreference>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.UserId, e.CalendarKey }).IsUnique();
            entity.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DraftAnnotationChange>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.DraftSessionId);
            // MoleculeId, JobTypeId, AreaId, DeskCompanyId, TabNameEn and TabNameHe (the rest of the anchor block of
            // CalendarFreeText, R103) are plain nullable columns on purpose: 05 §4 lists no foreign key for them here, and
            // with no navigation property EF adds none by convention.
            // Two partial unique indexes, one per kind of staged change (SQLite supports them; same HasIndex(expr, name)
            // overload as the DraftSession single-active indexes). NULL CellNoteId (an add, or a vanished note) is
            // distinct in a unique index, so rows without a live note are never limited.
            entity.HasIndex(e => new { e.DraftSessionId, e.ScopeKey, e.AnchorKind, e.Date, e.TargetId }, "UX_DraftAnnotationChanges_FreeText_Anchor")
                .IsUnique()
                .HasFilter(string.Create(CultureInfo.InvariantCulture, $"\"Op\" = {(int)DraftAnnotationOp.FreeTextSet}"));
            entity.HasIndex(e => new { e.DraftSessionId, e.CellNoteId }, "UX_DraftAnnotationChanges_Note_Target")
                .IsUnique()
                .HasFilter(string.Create(CultureInfo.InvariantCulture,
                    $"\"Op\" IN ({(int)DraftAnnotationOp.NoteEdit}, {(int)DraftAnnotationOp.NoteDelete})"));
            entity.HasOne(e => e.DraftSession).WithMany().HasForeignKey(e => e.DraftSessionId).OnDelete(DeleteBehavior.Cascade);
            // SetNull: a staged edit/delete whose note vanished is reported as a clash with only "keep live".
            entity.HasOne(e => e.CellNote).WithMany().HasForeignKey(e => e.CellNoteId).OnDelete(DeleteBehavior.SetNull);
            // Cascade, not SetNull: the user delete (Admin/Users) never fails, and a staged row ABOUT a deleted person has
            // no meaning without them — even when it points at their own person-day note.
            entity.HasOne(e => e.SubjectUser).WithMany().HasForeignKey(e => e.SubjectUserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.ShiftType).WithMany().HasForeignKey(e => e.ShiftTypeId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Tab).WithMany().HasForeignKey(e => e.TabId).OnDelete(DeleteBehavior.SetNull);
        });

        // Sidebar hide rules (PT-19). Global tables: no tenant filter (see the DbSets). The four filter columns of a rule are plain
        // nullable integers with NO foreign key: SetNull would widen a rule to "all" when its role template, job type, molecule or
        // desk is deleted, Restrict would block those delete flows; a stale id simply matches nobody. An item belongs to its rule
        // (Cascade) and is unique per (rule, key).
        modelBuilder.Entity<SidebarHideRule>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(120);
        });

        modelBuilder.Entity<SidebarHideRuleItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.NavKey).IsRequired().HasMaxLength(128);
            entity.HasIndex(e => new { e.RuleId, e.NavKey }).IsUnique();
            entity.HasOne(e => e.Rule).WithMany(r => r.Items).HasForeignKey(e => e.RuleId).OnDelete(DeleteBehavior.Cascade);
        });

        // Per-desk shift-type hide (PT-07, PD-4). One row per (desk, shift type). A deleted shift type or desk takes its hide rows (Cascade:
        // a hide row about nothing has no meaning, and neither delete flow may fail on it). HiddenByUserId is a plain stamp with NO foreign
        // key, so the user delete (Admin/Users) meets no new reference. The tenant filter ("the viewer's current desk") is registered with
        // the others above.
        modelBuilder.Entity<DeskHiddenShiftType>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.CompanyId, e.ShiftTypeId }).IsUnique();
            entity.HasOne(e => e.ShiftType).WithMany().HasForeignKey(e => e.ShiftTypeId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Company>().WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.Cascade);
        });

        // Configure Language Management
        // CompanyLanguageSettings: Unique index on CompanyId (one settings per company)
        modelBuilder.Entity<CompanyLanguageSettings>()
            .HasIndex(cls => cls.CompanyId)
            .IsUnique();

        modelBuilder.Entity<CompanyLanguageSettings>()
            .HasOne(cls => cls.Company)
            .WithMany()
            .HasForeignKey(cls => cls.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<CompanyLanguageSettings>()
            .HasOne(cls => cls.CreatedByUser)
            .WithMany()
            .HasForeignKey(cls => cls.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<CompanyLanguageSettings>()
            .HasOne(cls => cls.UpdatedByUser)
            .WithMany()
            .HasForeignKey(cls => cls.UpdatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        // CompanyLocalizationOverrides: Unique index on (CompanyId, Culture, ResourceKey)
        modelBuilder.Entity<CompanyLocalizationOverride>()
            .HasIndex(clo => new { clo.CompanyId, clo.Culture, clo.ResourceKey })
            .IsUnique();

        // Performance index for loading all overrides for a company/culture
        modelBuilder.Entity<CompanyLocalizationOverride>()
            .HasIndex(clo => new { clo.CompanyId, clo.Culture });

        modelBuilder.Entity<CompanyLocalizationOverride>()
            .HasOne(clo => clo.Company)
            .WithMany()
            .HasForeignKey(clo => clo.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<CompanyLocalizationOverride>()
            .HasOne(clo => clo.CreatedByUser)
            .WithMany()
            .HasForeignKey(clo => clo.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<CompanyLocalizationOverride>()
            .HasOne(clo => clo.UpdatedByUser)
            .WithMany()
            .HasForeignKey(clo => clo.UpdatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        // Configure OnDuty (Global/Public Table - No CompanyId)
        modelBuilder.Entity<OnDuty>()
            .Property(o => o.Date).HasConversion(dateConverter);

        // Index for querying on-duty by user and date
        modelBuilder.Entity<OnDuty>()
            .HasIndex(o => new { o.UserId, o.Date });

        // Index for querying by date (for calendar views)
        modelBuilder.Entity<OnDuty>()
            .HasIndex(o => o.Date);

        // Index for querying by date and type
        modelBuilder.Entity<OnDuty>()
            .HasIndex(o => new { o.Date, o.Type });

        // Unique constraint: Only one active on-duty per user per day per type
        // Filter ensures canceled on-duty assignments don't count toward uniqueness
        modelBuilder.Entity<OnDuty>()
            .HasIndex(o => new { o.UserId, o.Date, o.Type, o.CanceledAt })
            .IsUnique()
            .HasFilter("CanceledAt IS NULL");

        // Configure relationships
        modelBuilder.Entity<OnDuty>()
            .HasOne(o => o.User)
            .WithMany()
            .HasForeignKey(o => o.UserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation is optional due to query filters on AppUser

        modelBuilder.Entity<OnDuty>()
            .HasOne(o => o.Creator)
            .WithMany()
            .HasForeignKey(o => o.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation is optional due to query filters on AppUser

        modelBuilder.Entity<OnDuty>()
            .HasOne(o => o.Canceler)
            .WithMany()
            .HasForeignKey(o => o.CanceledBy)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation is optional due to query filters on AppUser

        // Justice redesign B4: the explicit on-call pool switch of a person for one duty type (Admin/Users column). Global like OnDuty
        // (no CompanyId, no query filter). One row per (user, type); with no row the pool is derived from the assignment history, so the
        // table starts empty. Deleting the user takes their switches (Cascade); deleting the person who set one only clears the audit stamp
        // (SetNull), so the switch survives its setter. TypeValue is deliberately not a foreign key: the built-in types have no config row.
        modelBuilder.Entity<UserOnDutyPool>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.HasIndex(p => new { p.UserId, p.TypeValue }).IsUnique();
            entity.HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AppUser>().WithMany().HasForeignKey(p => p.SetByUserId).OnDelete(DeleteBehavior.SetNull);
        });

        // Multitenancy Phase 2: Global query filters for automatic tenant scoping
        if (_tenantResolver != null)
        {
            // ShiftType: NO query filter — scope-based visibility (molecule/area), not tenant-based

            modelBuilder.Entity<ShiftInstance>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<ShiftAssignment>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<TimeOffRequest>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<SwapRequest>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<UserNotification>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<AuditLog>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<ProfileChangeAudit>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<Chore>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // SECURITY FIX: Add query filters for previously missing entities
            modelBuilder.Entity<AppUser>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<AppConfig>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<RoleAssignmentAudit>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<UserJoinRequest>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<TeamCalendar>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // DeskTeamView: saved dynamic (TargetCompany × JobType) views for /Calendar/Team.
            // Unlike TeamCalendar's filter, IsDeleted is included here so soft-deleted rows are
            // never visible through a normal query (defense in depth; services also filter explicitly).
            modelBuilder.Entity<DeskTeamView>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId() && !e.IsDeleted);

            // DistributionList: standard tenant filter for provenance/interceptor consistency.
            // NOTE: real visibility scope is the molecule — DistributionListService deliberately bypasses
            // this filter with IgnoreQueryFilters() + MoleculeId so lists are shared across all companies
            // in a molecule (same pattern as ShiftCalendarService.GetUsersForCalendarAsync).
            modelBuilder.Entity<DistributionList>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // EmailConfig: custom filter includes BOTH global (CompanyId = null) AND tenant-scoped configs
            modelBuilder.Entity<EmailConfig>()
                .HasQueryFilter(e => e.CompanyId == null || e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // JusticeTarget: same pattern as EmailConfig — Global/Area/Molecule rows have CompanyId = null
            // and must remain visible to every tenant; Company-scoped overrides match the active tenant.
            modelBuilder.Entity<JusticeTarget>()
                .HasQueryFilter(e => e.CompanyId == null || e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<Feedback>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // ✅ PHASE 19: Game scores query filter for tenant scoping
            modelBuilder.Entity<GameScore>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // Language Management: Query filters for tenant scoping
            modelBuilder.Entity<CompanyLanguageSettings>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<CompanyLocalizationOverride>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<EmailApiLog>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // Ops Console Scheduler: Query filters for tenant scoping
            modelBuilder.Entity<ShiftProgram>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<MasterProgram>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // Announcements Feed: Query filter for tenant scoping
            modelBuilder.Entity<Announcement>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // Excel Calendars: Query filter for UserDayNote tenant scoping
            modelBuilder.Entity<UserDayNote>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // Calendar Text Entry: Query filter for tenant scoping
            modelBuilder.Entity<CalendarTextEntry>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // Vacation Approval Rules: Query filter for tenant scoping
            modelBuilder.Entity<VacationApprovalRule>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // SECURITY FIX: Add missing query filters for entities with CompanyId + IBelongsToCompany
            modelBuilder.Entity<GriffinConfig>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<GriffinApiLog>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<EmailTemplateCustomization>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<OnDutyRoleSubscription>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<DailyNotificationPreference>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<NotificationCategoryMute>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<CalendarFeedToken>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // SECURITY FIX: Add query filters for API key entities (cross-tenant vulnerability)
            modelBuilder.Entity<ApiKey>()
                .HasQueryFilter(k => k.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<ApiKeyRequest>()
                .HasQueryFilter(r => r.CompanyId == _tenantResolver.GetCurrentTenantId());

            modelBuilder.Entity<CompanySettings>()
                .HasQueryFilter(cs => cs.CompanyId == _tenantResolver.GetCurrentTenantId());

            // PT-07: "Hide from my calendar" is per desk: a desk sees (and writes) only its own hide rows.
            modelBuilder.Entity<DeskHiddenShiftType>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // Note: ApiRequestLog does NOT have a query filter — CompanyId is nullable (logs unauthenticated attempts)

            // Home Rotation System: Query filters for tenant scoping
            modelBuilder.Entity<HomeType>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());
            modelBuilder.Entity<HomeTypeOverride>()
                .HasQueryFilter(e => e.CompanyId == _tenantResolver.GetCurrentTenantId());

            // Note: ProgramDay and MasterProgramItem don't need query filters - accessed through parent entities
            // Note: DirectorCompany does NOT have query filter - it's a cross-tenant mapping table
            // Note: OnDuty does NOT have query filter - it's a global/public table visible across all tenancies
        }

        // Configure OnDutyTypeConfig (Global Table - No query filter)
        modelBuilder.Entity<OnDutyTypeConfig>()
            .HasIndex(c => c.TypeValue)
            .IsUnique();

        modelBuilder.Entity<OnDutyTypeConfig>()
            .HasIndex(c => new { c.TypeValue, c.IsActive });

        // Configure EmailConfig
        // Unique constraint: Only one config per company (null CompanyId = global, also unique)
        modelBuilder.Entity<EmailConfig>()
            .HasIndex(ec => ec.CompanyId)
            .IsUnique()
            .HasFilter(null); // SQLite: allows one NULL row for global config

        modelBuilder.Entity<EmailConfig>()
            .HasOne<Company>()
            .WithMany()
            .HasForeignKey(ec => ec.CompanyId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // Configure EmailApiLog
        modelBuilder.Entity<EmailApiLog>()
            .HasIndex(e => new { e.CompanyId, e.Timestamp });

        modelBuilder.Entity<EmailApiLog>()
            .HasIndex(e => new { e.CompanyId, e.Success });

        modelBuilder.Entity<EmailApiLog>()
            .HasOne(e => e.Company)
            .WithMany()
            .HasForeignKey(e => e.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        // Configure Feedback
        modelBuilder.Entity<Feedback>()
            .HasIndex(f => new { f.CompanyId, f.CreatedAt });

        modelBuilder.Entity<Feedback>()
            .HasIndex(f => new { f.CompanyId, f.Status, f.CreatedAt });

        modelBuilder.Entity<Feedback>()
            .HasOne(f => f.Submitter)
            .WithMany()
            .HasForeignKey(f => f.SubmittedBy)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Feedback>()
            .HasOne(f => f.StatusUpdater)
            .WithMany()
            .HasForeignKey(f => f.StatusUpdatedBy)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // API Tables Configuration
        modelBuilder.Entity<ApiKey>()
            .HasIndex(k => k.CompanyId);

        modelBuilder.Entity<ApiKey>()
            .HasIndex(k => k.KeyHash).IsUnique();

        modelBuilder.Entity<ApiKey>()
            .HasOne(k => k.Company)
            .WithMany()
            .HasForeignKey(k => k.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        // CreatedBy is the key's OWNER (the requester; P0-08). Restrict: deleting a user removes their own keys
        // explicitly first (Pages/Admin/Users.cshtml.cs, UserCompanyTransferService).
        modelBuilder.Entity<ApiKey>()
            .HasOne(k => k.CreatedByUser)
            .WithMany()
            .HasForeignKey(k => k.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation is optional due to query filters

        // The approving administrator. SetNull: deleting the approver must leave the owner's key working.
        // Migration ApiKeyOwnerHashOnly adds this FK with a native ALTER TABLE ... ADD COLUMN ... REFERENCES
        // (no table rebuild), so its schema must stay exactly what this mapping produces.
        modelBuilder.Entity<ApiKey>()
            .HasOne(k => k.ApprovedByUser)
            .WithMany()
            .HasForeignKey(k => k.ApprovedByUserId)
            .OnDelete(DeleteBehavior.SetNull)
            .IsRequired(false);

        modelBuilder.Entity<ApiRequestLog>()
            .HasIndex(l => new { l.CompanyId, l.Timestamp });

        modelBuilder.Entity<ApiRequestLog>()
            .HasIndex(l => new { l.ApiKeyId, l.Timestamp });

        modelBuilder.Entity<ApiRequestLog>()
            .HasIndex(l => l.CorrelationId);

        modelBuilder.Entity<ApiRequestLog>()
            .HasOne(l => l.ApiKey)
            .WithMany()
            .HasForeignKey(l => l.ApiKeyId)
            .OnDelete(DeleteBehavior.SetNull);

        // Configure ApiKeyRequest
        modelBuilder.Entity<ApiKeyRequest>()
            .HasIndex(r => new { r.CompanyId, r.Status, r.RequestedAt });

        modelBuilder.Entity<ApiKeyRequest>()
            .HasIndex(r => new { r.RequestedBy, r.Status });

        modelBuilder.Entity<ApiKeyRequest>()
            .HasOne(r => r.Company)
            .WithMany()
            .HasForeignKey(r => r.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ApiKeyRequest>()
            .HasOne(r => r.RequestedByUser)
            .WithMany()
            .HasForeignKey(r => r.RequestedBy)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Optional due to query filters on AppUser

        modelBuilder.Entity<ApiKeyRequest>()
            .HasOne(r => r.ReviewedByUser)
            .WithMany()
            .HasForeignKey(r => r.ReviewedBy)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<ApiKeyRequest>()
            .HasOne(r => r.GeneratedApiKey)
            .WithMany()
            .HasForeignKey(r => r.GeneratedApiKeyId)
            .OnDelete(DeleteBehavior.SetNull)
            .IsRequired(false);

        // Configure TeamCalendar
        modelBuilder.Entity<TeamCalendar>()
            .HasIndex(tc => new { tc.CompanyId, tc.OwnerId, tc.Name })
            .IsUnique()
            .HasFilter("IsDeleted = 0"); // Unique name per owner when not deleted

        modelBuilder.Entity<TeamCalendar>()
            .HasIndex(tc => new { tc.CompanyId, tc.OwnerId, tc.CreatedAt });

        modelBuilder.Entity<TeamCalendar>()
            .HasOne(tc => tc.Company)
            .WithMany()
            .HasForeignKey(tc => tc.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<TeamCalendar>()
            .HasOne(tc => tc.Owner)
            .WithMany()
            .HasForeignKey(tc => tc.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);

        // Configure DeskTeamView (saved dynamic Company×JobType team-table views; deliberately
        // separate from TeamCalendar so these never leak into /MyTeam — see
        // docs/superpowers/specs/2026-07-14-ui-batch-and-team-page-design.md #9.4)
        modelBuilder.Entity<DeskTeamView>()
            .HasIndex(v => new { v.CompanyId, v.OwnerId, v.Name })
            .IsUnique()
            .HasFilter("IsDeleted = 0"); // Unique name per owner when not deleted

        modelBuilder.Entity<DeskTeamView>()
            .HasOne(v => v.Company)
            .WithMany()
            .HasForeignKey(v => v.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<DeskTeamView>()
            .HasOne(v => v.Owner)
            .WithMany()
            .HasForeignKey(v => v.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);

        // Configure TeamCalendarMember
        modelBuilder.Entity<TeamCalendarMember>()
            .HasIndex(tcm => new { tcm.TeamCalendarId, tcm.MemberUserId })
            .IsUnique(); // One member per calendar

        modelBuilder.Entity<TeamCalendarMember>()
            .HasIndex(tcm => tcm.MemberUserId); // For querying member's calendars

        modelBuilder.Entity<TeamCalendarMember>()
            .HasOne(tcm => tcm.TeamCalendar)
            .WithMany(tc => tc.Members)
            .HasForeignKey(tcm => tcm.TeamCalendarId)
            .OnDelete(DeleteBehavior.Cascade); // Delete members when calendar deleted

        modelBuilder.Entity<TeamCalendarMember>()
            .HasOne(tcm => tcm.Member)
            .WithMany()
            .HasForeignKey(tcm => tcm.MemberUserId)
            .OnDelete(DeleteBehavior.Restrict);

        // Configure DistributionList (molecule-scoped, shared user groups for calendar organization)
        modelBuilder.Entity<DistributionList>()
            .Property(dl => dl.Name)
            .UseCollation("NOCASE"); // case-insensitive (ASCII-folding; Hebrew has no case) — makes the unique index case-insensitive

        modelBuilder.Entity<DistributionList>()
            .HasIndex(dl => new { dl.MoleculeId, dl.Name })
            .IsUnique(); // one list name per molecule (case-insensitive via Name's NOCASE collation)

        modelBuilder.Entity<DistributionList>()
            .HasIndex(dl => dl.CompanyId); // provenance lookups

        modelBuilder.Entity<DistributionList>()
            .HasOne(dl => dl.Company)
            .WithMany()
            .HasForeignKey(dl => dl.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<DistributionList>()
            .HasOne(dl => dl.Molecule)
            .WithMany()
            .HasForeignKey(dl => dl.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<DistributionList>()
            .HasOne(dl => dl.Creator)
            .WithMany()
            .HasForeignKey(dl => dl.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        // Configure DistributionListMember (join entity — tenancy scoped via parent list)
        modelBuilder.Entity<DistributionListMember>()
            .HasIndex(dlm => new { dlm.DistributionListId, dlm.UserId })
            .IsUnique(); // one membership per (list, user)

        modelBuilder.Entity<DistributionListMember>()
            .HasIndex(dlm => dlm.UserId); // for querying a user's lists

        modelBuilder.Entity<DistributionListMember>()
            .HasOne(dlm => dlm.DistributionList)
            .WithMany(dl => dl.Members)
            .HasForeignKey(dlm => dlm.DistributionListId)
            .OnDelete(DeleteBehavior.Cascade); // delete members when list deleted

        modelBuilder.Entity<DistributionListMember>()
            .HasOne(dlm => dlm.User)
            .WithMany()
            .HasForeignKey(dlm => dlm.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        // Per-user calendar ordering (categories + rows). NOT company-scoped — no global query filter.
        modelBuilder.Entity<UserCalendarRowOrder>()
            .HasIndex(o => new { o.UserId, o.ContextKey, o.GroupId, o.RowId })
            .IsUnique();
        modelBuilder.Entity<UserCalendarRowOrder>()
            .HasIndex(o => new { o.UserId, o.ContextKey });

        // Per-user calendar column widths. NOT company-scoped — no global query filter.
        modelBuilder.Entity<UserCalendarColumnWidth>()
            .HasIndex(w => new { w.UserId, w.ContextKey, w.ColumnKey })
            .IsUnique();
        modelBuilder.Entity<UserCalendarColumnWidth>()
            .HasIndex(w => new { w.UserId, w.ContextKey });

        // Per-user "Who is on Shift" monitored shift selections. NOT company-scoped — no global query filter.
        modelBuilder.Entity<UserMonitoredShift>()
            .HasIndex(m => new { m.UserId, m.ShiftTypeId })
            .IsUnique();

        // ✅ PHASE 19: Configure GameScore entity
        modelBuilder.Entity<GameScore>()
            .HasIndex(gs => new { gs.CompanyId, gs.Score })
            .IsDescending(false, true); // CompanyId ascending, Score descending for leaderboard

        modelBuilder.Entity<GameScore>()
            .HasIndex(gs => new { gs.CompanyId, gs.CurrentMonth, gs.Score })
            .IsDescending(false, false, true); // For monthly leaderboard

        modelBuilder.Entity<GameScore>()
            .HasIndex(gs => new { gs.UserId, gs.PlayedAt }); // For user's score history

        modelBuilder.Entity<GameScore>()
            .HasOne(gs => gs.User)
            .WithMany()
            .HasForeignKey(gs => gs.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<GameScore>()
            .HasOne(gs => gs.Company)
            .WithMany()
            .HasForeignKey(gs => gs.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        // Email Template Customization configuration
        modelBuilder.Entity<EmailTemplateCustomization>()
            .HasIndex(e => new { e.CompanyId, e.TemplateType })
            .IsUnique(); // One template per company per type

        modelBuilder.Entity<EmailTemplateCustomization>()
            .HasOne(e => e.Company)
            .WithMany()
            .HasForeignKey(e => e.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);

        // ========================================
        // v3.0 Organizational Hierarchy Configurations
        // ========================================

        // Project → Area relationship
        modelBuilder.Entity<Area>()
            .HasOne(a => a.Project)
            .WithMany(p => p.Areas)
            .HasForeignKey(a => a.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        // Area → Molecule relationship
        modelBuilder.Entity<Molecule>()
            .HasOne(m => m.Area)
            .WithMany(a => a.Molecules)
            .HasForeignKey(m => m.AreaId)
            .OnDelete(DeleteBehavior.Restrict);

        // Molecule → Company relationship
        modelBuilder.Entity<Company>()
            .HasOne(c => c.Molecule)
            .WithMany(m => m.Companies)
            .HasForeignKey(c => c.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Nullable during migration period

        // Molecule → Department relationship
        modelBuilder.Entity<Department>()
            .HasOne(d => d.Molecule)
            .WithMany(m => m.Departments)
            .HasForeignKey(d => d.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict);

        // Area → JobType relationship (JobTypes are Area-scoped)
        modelBuilder.Entity<JobType>()
            .HasOne(jt => jt.Area)
            .WithMany(a => a.JobTypes)
            .HasForeignKey(jt => jt.AreaId)
            .OnDelete(DeleteBehavior.Restrict);

        // JobType → Molecule (optional molecule-specific scoping)
        modelBuilder.Entity<JobType>()
            .HasOne(jt => jt.Molecule)
            .WithMany()
            .HasForeignKey(jt => jt.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<JobType>()
            .HasIndex(jt => jt.MoleculeId);

        // AppUser → JobType relationship
        modelBuilder.Entity<AppUser>()
            .HasOne(u => u.JobType)
            .WithMany(jt => jt.Users)
            .HasForeignKey(u => u.JobTypeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // AppUser → Department relationship
        modelBuilder.Entity<AppUser>()
            .HasOne(u => u.Department)
            .WithMany(d => d.Users)
            .HasForeignKey(u => u.DepartmentId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // ========================================
        // ShiftGrouping Configurations
        // ========================================

        // ShiftGrouping → Molecule relationship
        modelBuilder.Entity<ShiftGrouping>()
            .HasOne(sg => sg.Molecule)
            .WithMany(m => m.ShiftGroupings)
            .HasForeignKey(sg => sg.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict);

        // ShiftGrouping → JobType relationship (for per-Molecule/JobType groupings)
        modelBuilder.Entity<ShiftGrouping>()
            .HasOne(sg => sg.JobType)
            .WithMany()
            .HasForeignKey(sg => sg.JobTypeId)
            .OnDelete(DeleteBehavior.SetNull);

        // Unique index for ShiftGrouping (Molecule, JobType, Name) when JobType is set
        modelBuilder.Entity<ShiftGrouping>()
            .HasIndex(sg => new { sg.MoleculeId, sg.JobTypeId, sg.Name })
            .IsUnique()
            .HasFilter("JobTypeId IS NOT NULL");

        // ShiftGroupingCompany: Composite primary key
        modelBuilder.Entity<ShiftGroupingCompany>()
            .HasKey(sgc => new { sgc.ShiftGroupingId, sgc.CompanyId });

        modelBuilder.Entity<ShiftGroupingCompany>()
            .HasOne(sgc => sgc.ShiftGrouping)
            .WithMany(sg => sg.Companies)
            .HasForeignKey(sgc => sgc.ShiftGroupingId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ShiftGroupingCompany>()
            .HasOne(sgc => sgc.Company)
            .WithMany()
            .HasForeignKey(sgc => sgc.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        // ShiftGroupingJobType: Composite primary key
        modelBuilder.Entity<ShiftGroupingJobType>()
            .HasKey(sgjt => new { sgjt.ShiftGroupingId, sgjt.JobTypeId });

        modelBuilder.Entity<ShiftGroupingJobType>()
            .HasOne(sgjt => sgjt.ShiftGrouping)
            .WithMany(sg => sg.JobTypes)
            .HasForeignKey(sgjt => sgjt.ShiftGroupingId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ShiftGroupingJobType>()
            .HasOne(sgjt => sgjt.JobType)
            .WithMany()
            .HasForeignKey(sgjt => sgjt.JobTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        // ========================================
        // ShiftCategory Configurations
        // ShiftCategory: NO query filter — molecule-scoped visibility (like ShiftType/ShiftGrouping),
        // not tenant-based. Filtered explicitly by MoleculeId at every call site.
        // ========================================

        modelBuilder.Entity<ShiftCategory>()
            .HasOne(sc => sc.Molecule)
            .WithMany()
            .HasForeignKey(sc => sc.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict);

        // Lookup index + unique category name within a molecule
        modelBuilder.Entity<ShiftCategory>()
            .HasIndex(sc => sc.MoleculeId);
        modelBuilder.Entity<ShiftCategory>()
            .HasIndex(sc => new { sc.MoleculeId, sc.Name })
            .IsUnique();

        // ShiftType → ShiftCategory: a shift element belongs to at most one category.
        // SetNull so deleting a category un-categorizes its shift types rather than deleting them.
        modelBuilder.Entity<ShiftType>()
            .HasOne(st => st.Category)
            .WithMany(sc => sc.ShiftTypes)
            .HasForeignKey(st => st.CategoryId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<ShiftType>()
            .HasIndex(st => st.CategoryId);

        // UserShiftCategory: many-to-many user ↔ category, unique per pair.
        modelBuilder.Entity<UserShiftCategory>()
            .HasIndex(usc => new { usc.UserId, usc.ShiftCategoryId })
            .IsUnique();

        modelBuilder.Entity<UserShiftCategory>()
            .HasOne(usc => usc.User)
            .WithMany(u => u.ShiftCategories)
            .HasForeignKey(usc => usc.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserShiftCategory>()
            .HasOne(usc => usc.ShiftCategory)
            .WithMany(sc => sc.Members)
            .HasForeignKey(usc => usc.ShiftCategoryId)
            .OnDelete(DeleteBehavior.Cascade);

        // ========================================
        // ShiftTab Configurations (לשונית — molecule sub-calendars)
        // ShiftTab / ShiftTabCompany: NO query filter — molecule-scoped visibility (like ShiftCategory),
        // not tenant-based. Isolation rests on explicit MoleculeId checks at every call site.
        // ========================================

        modelBuilder.Entity<ShiftTab>()
            .HasOne(t => t.Molecule)
            .WithMany()
            .HasForeignKey(t => t.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ShiftTab>()
            .HasOne(t => t.JobType)
            .WithMany()
            .HasForeignKey(t => t.JobTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        // Lookup index + dual-name uniqueness within a (molecule, jobtype) scope.
        modelBuilder.Entity<ShiftTab>()
            .HasIndex(t => new { t.MoleculeId, t.JobTypeId });
        modelBuilder.Entity<ShiftTab>()
            .HasIndex(t => new { t.MoleculeId, t.JobTypeId, t.NameEn })
            .IsUnique();
        modelBuilder.Entity<ShiftTab>()
            .HasIndex(t => new { t.MoleculeId, t.JobTypeId, t.NameHe })
            .IsUnique();
        // SQLite treats NULL as DISTINCT in a UNIQUE index, so the (Molecule, JobTypeId, Name*) indexes above
        // do NOT enforce dual-name uniqueness for Tech tabs (JobTypeId IS NULL). Filtered companion indexes
        // close the null-jobtype hole (same NULL-distinctness split as the DraftSession single-active indexes).
        modelBuilder.Entity<ShiftTab>()
            .HasIndex(t => new { t.MoleculeId, t.NameEn }, "UX_ShiftTabs_MoleculeId_NameEn_NullJob")
            .IsUnique()
            .HasFilter("\"JobTypeId\" IS NULL");
        modelBuilder.Entity<ShiftTab>()
            .HasIndex(t => new { t.MoleculeId, t.NameHe }, "UX_ShiftTabs_MoleculeId_NameHe_NullJob")
            .IsUnique()
            .HasFilter("\"JobTypeId\" IS NULL");

        // ShiftTabShiftType: many-to-many shift-type membership (replaces ShiftType.TabId). Composite PK;
        // both FKs cascade so deleting a tab (or a shift type) drops the link.
        modelBuilder.Entity<ShiftTabShiftType>()
            .HasKey(x => new { x.ShiftTabId, x.ShiftTypeId });
        modelBuilder.Entity<ShiftTabShiftType>()
            .HasOne(x => x.ShiftTab)
            .WithMany(t => t.ShiftTypes)
            .HasForeignKey(x => x.ShiftTabId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ShiftTabShiftType>()
            .HasOne(x => x.ShiftType)
            .WithMany()
            .HasForeignKey(x => x.ShiftTypeId)
            .OnDelete(DeleteBehavior.Cascade);

        // ShiftTabGroup: a category owned by ONE tab (view only). Cascade with the tab; deleting it only clears the TabGroupId of the tab's rows.
        modelBuilder.Entity<ShiftTabGroup>()
            .Property(g => g.Name).HasMaxLength(ShiftTabGroup.MaxNameLength);
        modelBuilder.Entity<ShiftTabGroup>()
            .Property(g => g.Color).HasMaxLength(7);
        modelBuilder.Entity<ShiftTabGroup>()
            .HasOne(g => g.ShiftTab)
            .WithMany(t => t.OwnCategories)
            .HasForeignKey(g => g.ShiftTabId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ShiftTabGroup>()
            .HasIndex(g => g.ShiftTabId);
        modelBuilder.Entity<ShiftTabShiftType>()
            .HasOne(x => x.TabGroup)
            .WithMany()
            .HasForeignKey(x => x.TabGroupId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<ShiftTabShiftType>()
            .HasIndex(x => x.TabGroupId);

        // ShiftTabCategory: the shift categories a tab shows (view only; eligibility still reads ShiftType.CategoryId). Composite PK; both FKs cascade.
        modelBuilder.Entity<ShiftTabCategory>()
            .HasKey(x => new { x.ShiftTabId, x.ShiftCategoryId });
        modelBuilder.Entity<ShiftTabCategory>()
            .HasOne(x => x.ShiftTab)
            .WithMany(t => t.Categories)
            .HasForeignKey(x => x.ShiftTabId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ShiftTabCategory>()
            .HasOne(x => x.ShiftCategory)
            .WithMany()
            .HasForeignKey(x => x.ShiftCategoryId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ShiftTabCategory>()
            .HasIndex(x => x.ShiftCategoryId);

        // ShiftTabCompany: many-to-many company membership (a company may be on several tabs). Composite PK
        // (no more UNIQUE(CompanyId)); both FKs cascade.
        modelBuilder.Entity<ShiftTabCompany>()
            .HasKey(tc => new { tc.ShiftTabId, tc.CompanyId });
        modelBuilder.Entity<ShiftTabCompany>()
            .HasOne(tc => tc.ShiftTab)
            .WithMany(t => t.Companies)
            .HasForeignKey(tc => tc.ShiftTabId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ShiftTabCompany>()
            .HasOne(tc => tc.Company)
            .WithMany()
            .HasForeignKey(tc => tc.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);

        // UserShiftTabPreference: per-user remembered tab per (molecule, jobtype). TabId → ShiftTab SetNull.
        modelBuilder.Entity<UserShiftTabPreference>()
            .HasIndex(p => new { p.UserId, p.MoleculeId, p.JobTypeId })
            .IsUnique();
        // NULL-distinctness: the index above doesn't enforce one-pref-per-(user,molecule) for Tech
        // (JobTypeId IS NULL) — a filtered companion closes the hole (else duplicate prefs accumulate and
        // GetLastTabAsync's FirstOrDefault picks an arbitrary one). This was a regression from the old
        // non-null UNIQUE(UserId, MoleculeId).
        modelBuilder.Entity<UserShiftTabPreference>()
            .HasIndex(p => new { p.UserId, p.MoleculeId }, "UX_UserShiftTabPreferences_UserId_MoleculeId_NullJob")
            .IsUnique()
            .HasFilter("\"JobTypeId\" IS NULL");
        modelBuilder.Entity<UserShiftTabPreference>()
            .HasOne(p => p.Tab)
            .WithMany()
            .HasForeignKey(p => p.TabId)
            .OnDelete(DeleteBehavior.SetNull);

        // ========================================
        // Draft Mode Configurations
        // DraftSession + per-surface cell tables: NO query filter — private sandboxes keyed by OwnerUserId,
        // scoped by molecule (shifts/chores) or global (on-call). Draft Mode spans all three calendars (Spec F).
        // ========================================

        // Single-active invariant (Spec F §3) — per-surface FILTERED-UNIQUE indexes over each surface's full
        // scope tuple, filtered to Status = 0 (Active). Two tabs can no longer open two Active sessions for
        // the same scope (which made GetActiveDraft FirstOrDefault an arbitrary one). SQLite supports these.
        // Committed/Discarded rows are exempt (the filter), so a scope can be re-drafted after commit/discard.
        // Shifts: one Active draft per (owner, molecule, jobType, week). Split into two filtered-unique
        // indexes because SQLite treats NULL as DISTINCT in a UNIQUE index — a single index over the
        // nullable JobTypeId would NOT block two molecule-mode (JobTypeId IS NULL) drafts for the same scope.
        // NOTE: several of these partial indexes share the same column tuple (e.g. Shifts_NullJob and
        // Chores are both {Owner,Surface,MoleculeId,WeekStart}). EF Core keys an index by its columns, so
        // HasIndex(expr).HasDatabaseName(name) would COLLAPSE same-column indexes into one. Use the
        // HasIndex(expr, name) overload, which keys each index by name and allows multiple over the same
        // columns with different filters.
        modelBuilder.Entity<DraftSession>()
            .HasIndex(d => new { d.OwnerUserId, d.Surface, d.MoleculeId, d.JobTypeId, d.WeekStart }, "UX_DraftSessions_Active_Shifts")
            .IsUnique()
            .HasFilter("\"Status\" = 0 AND \"Surface\" = 0 AND \"JobTypeId\" IS NOT NULL");

        modelBuilder.Entity<DraftSession>()
            .HasIndex(d => new { d.OwnerUserId, d.Surface, d.MoleculeId, d.WeekStart }, "UX_DraftSessions_Active_Shifts_NullJob")
            .IsUnique()
            .HasFilter("\"Status\" = 0 AND \"Surface\" = 0 AND \"JobTypeId\" IS NULL");

        modelBuilder.Entity<DraftSession>()
            .HasIndex(d => new { d.OwnerUserId, d.Surface, d.MoleculeId, d.WeekStart }, "UX_DraftSessions_Active_Chores")
            .IsUnique()
            .HasFilter("\"Status\" = 0 AND \"Surface\" = 1");

        // On-Call: same NULL-distinctness split for the nullable AreaId (AreaId IS NULL = the all-areas draft).
        modelBuilder.Entity<DraftSession>()
            .HasIndex(d => new { d.OwnerUserId, d.Surface, d.AreaId, d.WeekStart }, "UX_DraftSessions_Active_OnCall")
            .IsUnique()
            .HasFilter("\"Status\" = 0 AND \"Surface\" = 2 AND \"AreaId\" IS NOT NULL");

        modelBuilder.Entity<DraftSession>()
            .HasIndex(d => new { d.OwnerUserId, d.Surface, d.WeekStart }, "UX_DraftSessions_Active_OnCall_AllAreas")
            .IsUnique()
            .HasFilter("\"Status\" = 0 AND \"Surface\" = 2 AND \"AreaId\" IS NULL");

        modelBuilder.Entity<DraftSession>()
            .HasOne(d => d.Owner)
            .WithMany()
            .HasForeignKey(d => d.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<DraftCell>()
            .HasOne(c => c.DraftSession)
            .WithMany(d => d.Cells)
            .HasForeignKey(c => c.DraftSessionId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<DraftCell>()
            .HasIndex(c => new { c.DraftSessionId, c.ShiftTypeId, c.WorkDate })
            .IsUnique();

        modelBuilder.Entity<DraftChoreCell>()
            .HasOne(c => c.DraftSession)
            .WithMany(d => d.ChoreCells)
            .HasForeignKey(c => c.DraftSessionId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<DraftChoreCell>()
            .HasIndex(c => new { c.DraftSessionId, c.UserId, c.WorkDate })
            .IsUnique();

        modelBuilder.Entity<DraftDutyCell>()
            .HasOne(c => c.DraftSession)
            .WithMany(d => d.DutyCells)
            .HasForeignKey(c => c.DraftSessionId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<DraftDutyCell>()
            .HasIndex(c => new { c.DraftSessionId, c.DutyTypeValue, c.WorkDate })
            .IsUnique();

        // ========================================
        // Grant System Configurations
        // ========================================

        // GrantType unique key constraint
        modelBuilder.Entity<GrantType>()
            .HasIndex(gt => gt.Key)
            .IsUnique();

        modelBuilder.Entity<GrantType>()
            .HasOne(gt => gt.CreatedByUser)
            .WithMany()
            .HasForeignKey(gt => gt.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // Grant relationships
        modelBuilder.Entity<Grant>()
            .HasOne(g => g.User)
            .WithMany()
            .HasForeignKey(g => g.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Grant>()
            .HasOne(g => g.GrantType)
            .WithMany(gt => gt.Grants)
            .HasForeignKey(g => g.GrantTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Grant>()
            .HasOne(g => g.GrantedByUser)
            .WithMany()
            .HasForeignKey(g => g.GrantedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<Grant>()
            .HasOne(g => g.Project)
            .WithMany()
            .HasForeignKey(g => g.ProjectId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<Grant>()
            .HasOne(g => g.Area)
            .WithMany()
            .HasForeignKey(g => g.AreaId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<Grant>()
            .HasOne(g => g.Molecule)
            .WithMany()
            .HasForeignKey(g => g.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<Grant>()
            .HasOne(g => g.Department)
            .WithMany()
            .HasForeignKey(g => g.DepartmentId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<Grant>()
            .HasOne(g => g.Company)
            .WithMany()
            .HasForeignKey(g => g.CompanyId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<Grant>()
            .HasOne(g => g.JobType)
            .WithMany()
            .HasForeignKey(g => g.JobTypeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // Grant indexes for query performance
        modelBuilder.Entity<Grant>()
            .HasIndex(g => new { g.UserId, g.GrantTypeId });

        modelBuilder.Entity<Grant>()
            .HasIndex(g => g.GrantTypeId);

        // RoleTemplate unique key constraint
        modelBuilder.Entity<RoleTemplate>()
            .HasIndex(rt => rt.Key)
            .IsUnique();

        // RoleTemplateGrant relationships
        modelBuilder.Entity<RoleTemplateGrant>()
            .HasOne(rtg => rtg.RoleTemplate)
            .WithMany(rt => rt.AutoGrants)
            .HasForeignKey(rtg => rtg.RoleTemplateId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<RoleTemplateGrant>()
            .HasOne(rtg => rtg.GrantType)
            .WithMany(gt => gt.RoleTemplateGrants)
            .HasForeignKey(rtg => rtg.GrantTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        // RoleTemplateGrant unique constraint (one grant per role template per JobType)
        // Includes TargetJobTypeId to support dual-JobType grants (e.g., BRDirector ApproveVacations for BR + Hakam)
        modelBuilder.Entity<RoleTemplateGrant>()
            .HasIndex(rtg => new { rtg.RoleTemplateId, rtg.GrantTypeId, rtg.TargetJobTypeId })
            .IsUnique();

        // Shipped grants the Owner removed on purpose: the boot seeding must not put them back (H7).
        modelBuilder.Entity<RoleTemplateGrantExclusion>()
            .HasIndex(e => new { e.RoleTemplateId, e.GrantTypeId, e.TargetJobTypeId })
            .IsUnique();
        modelBuilder.Entity<RoleTemplateGrantExclusion>()
            .HasOne<RoleTemplate>().WithMany().HasForeignKey(e => e.RoleTemplateId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<RoleTemplateGrantExclusion>()
            .HasOne<GrantType>().WithMany().HasForeignKey(e => e.GrantTypeId).OnDelete(DeleteBehavior.Cascade);

        // AppUser → RoleTemplate relationship
        modelBuilder.Entity<AppUser>()
            .HasOne(u => u.RoleTemplate)
            .WithMany()
            .HasForeignKey(u => u.RoleTemplateId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // AppUser → HomeType relationship
        modelBuilder.Entity<AppUser>()
            .HasOne(u => u.HomeType)
            .WithMany()
            .HasForeignKey(u => u.HomeTypeId)
            .OnDelete(DeleteBehavior.SetNull)
            .IsRequired(false);

        // HomeType → Creator relationship (no reverse nav on AppUser)
        modelBuilder.Entity<HomeType>()
            .HasOne(h => h.Creator)
            .WithMany()
            .HasForeignKey(h => h.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        // HomeTypeOverride → User/Creator relationships (no reverse nav on AppUser)
        modelBuilder.Entity<HomeTypeOverride>()
            .HasOne(o => o.User)
            .WithMany()
            .HasForeignKey(o => o.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<HomeTypeOverride>()
            .HasOne(o => o.Creator)
            .WithMany()
            .HasForeignKey(o => o.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        // HomeTypeOverride → HomeType relationship
        modelBuilder.Entity<HomeTypeOverride>()
            .HasOne(o => o.HomeType)
            .WithMany()
            .HasForeignKey(o => o.HomeTypeId)
            .OnDelete(DeleteBehavior.Cascade);

        // HomeTypeOverride → User (unique per HomeType+User)
        modelBuilder.Entity<HomeTypeOverride>()
            .HasIndex(o => new { o.HomeTypeId, o.UserId })
            .IsUnique();

        // UserJoinRequest → RoleTemplate relationship
        modelBuilder.Entity<UserJoinRequest>()
            .HasOne(jr => jr.RequestedRoleTemplate)
            .WithMany()
            .HasForeignKey(jr => jr.RequestedRoleTemplateId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // RoleTemplateJobTypeLabel relationships
        modelBuilder.Entity<RoleTemplateJobTypeLabel>()
            .HasOne(rtjl => rtjl.RoleTemplate)
            .WithMany(rt => rt.JobTypeLabels)
            .HasForeignKey(rtjl => rtjl.RoleTemplateId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<RoleTemplateJobTypeLabel>()
            .HasOne(rtjl => rtjl.JobType)
            .WithMany()
            .HasForeignKey(rtjl => rtjl.JobTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        // RoleTemplateJobTypeLabel composite index for lookup performance
        modelBuilder.Entity<RoleTemplateJobTypeLabel>()
            .HasIndex(rtjl => new { rtjl.RoleTemplateId, rtjl.JobTypeId })
            .IsUnique();

        // RoleAssignmentAudit → RoleTemplate relationships (From/To audit trail)
        modelBuilder.Entity<RoleAssignmentAudit>()
            .HasOne<RoleTemplate>()
            .WithMany()
            .HasForeignKey(ra => ra.FromRoleTemplateId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<RoleAssignmentAudit>()
            .HasOne<RoleTemplate>()
            .WithMany()
            .HasForeignKey(ra => ra.ToRoleTemplateId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // UserRoleAssignment relationships
        modelBuilder.Entity<UserRoleAssignment>()
            .HasOne(ura => ura.User)
            .WithMany()
            .HasForeignKey(ura => ura.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserRoleAssignment>()
            .HasOne(ura => ura.RoleTemplate)
            .WithMany(rt => rt.UserRoles)
            .HasForeignKey(ura => ura.RoleTemplateId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<UserRoleAssignment>()
            .HasOne(ura => ura.AssignedByUser)
            .WithMany()
            .HasForeignKey(ura => ura.AssignedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<UserRoleAssignment>()
            .HasOne(ura => ura.Company)
            .WithMany()
            .HasForeignKey(ura => ura.CompanyId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<UserRoleAssignment>()
            .HasOne(ura => ura.Department)
            .WithMany()
            .HasForeignKey(ura => ura.DepartmentId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<UserRoleAssignment>()
            .HasOne(ura => ura.Molecule)
            .WithMany()
            .HasForeignKey(ura => ura.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<UserRoleAssignment>()
            .HasOne(ura => ura.Area)
            .WithMany()
            .HasForeignKey(ura => ura.AreaId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<UserRoleAssignment>()
            .HasOne(ura => ura.JobType)
            .WithMany()
            .HasForeignKey(ura => ura.JobTypeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // UserRoleAssignment indexes
        modelBuilder.Entity<UserRoleAssignment>()
            .HasIndex(ura => new { ura.UserId, ura.RoleTemplateId, ura.IsActive });

        // ========================================
        // Settings Hierarchy Configurations
        // ========================================

        // AreaSettings: One settings per Area
        modelBuilder.Entity<AreaSettings>()
            .HasIndex(asetting => asetting.AreaId)
            .IsUnique();

        modelBuilder.Entity<AreaSettings>()
            .HasOne(asetting => asetting.Area)
            .WithOne(a => a.Settings)
            .HasForeignKey<AreaSettings>(asetting => asetting.AreaId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<AreaSettings>()
            .HasOne(asetting => asetting.UpdatedByUser)
            .WithMany()
            .HasForeignKey(asetting => asetting.UpdatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // MoleculeSettings: One settings per Molecule
        modelBuilder.Entity<MoleculeSettings>()
            .HasIndex(msetting => msetting.MoleculeId)
            .IsUnique();

        modelBuilder.Entity<MoleculeSettings>()
            .HasOne(msetting => msetting.Molecule)
            .WithOne(m => m.Settings)
            .HasForeignKey<MoleculeSettings>(msetting => msetting.MoleculeId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<MoleculeSettings>()
            .HasOne(msetting => msetting.UpdatedByUser)
            .WithMany()
            .HasForeignKey(msetting => msetting.UpdatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // CompanySettings: One settings per Company
        modelBuilder.Entity<CompanySettings>()
            .HasIndex(csetting => csetting.CompanyId)
            .IsUnique();

        modelBuilder.Entity<CompanySettings>()
            .HasOne(csetting => csetting.Company)
            .WithMany()
            .HasForeignKey(csetting => csetting.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<CompanySettings>()
            .HasOne(csetting => csetting.UpdatedByUser)
            .WithMany()
            .HasForeignKey(csetting => csetting.UpdatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // ========================================
        // Circle/Friends System Configurations
        // ========================================

        // UserFriendship: Self-referencing relationship
        modelBuilder.Entity<UserFriendship>()
            .HasOne(uf => uf.User)
            .WithMany()
            .HasForeignKey(uf => uf.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserFriendship>()
            .HasOne(uf => uf.Friend)
            .WithMany()
            .HasForeignKey(uf => uf.FriendId)
            .OnDelete(DeleteBehavior.Restrict);  // Prevent cascade loop

        // Unique constraint: One friendship per user pair
        modelBuilder.Entity<UserFriendship>()
            .HasIndex(uf => new { uf.UserId, uf.FriendId })
            .IsUnique();

        // Index for querying user's friends
        modelBuilder.Entity<UserFriendship>()
            .HasIndex(uf => uf.FriendId);

        // ========================================
        // Smart Task System Configurations
        // ========================================

        modelBuilder.Entity<SetupTask>()
            .HasOne(st => st.Molecule)
            .WithMany()
            .HasForeignKey(st => st.MoleculeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<SetupTask>()
            .HasOne(st => st.Company)
            .WithMany()
            .HasForeignKey(st => st.CompanyId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<SetupTask>()
            .HasOne(st => st.JobType)
            .WithMany()
            .HasForeignKey(st => st.JobTypeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<SetupTask>()
            .HasOne(st => st.SuggestedUser)
            .WithMany()
            .HasForeignKey(st => st.SuggestedUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        modelBuilder.Entity<SetupTask>()
            .HasOne(st => st.AssignedToUser)
            .WithMany()
            .HasForeignKey(st => st.AssignedToUserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<SetupTask>()
            .HasOne(st => st.CompletedByUser)
            .WithMany()
            .HasForeignKey(st => st.CompletedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // SetupTask indexes
        modelBuilder.Entity<SetupTask>()
            .HasIndex(st => new { st.AssignedToUserId, st.Status });

        modelBuilder.Entity<SetupTask>()
            .HasIndex(st => new { st.MoleculeId, st.Status });

        // ========================================
        // Feature Flag Configurations
        // ========================================

        // Unique index: one flag per name/company/user combination
        modelBuilder.Entity<FeatureFlag>()
            .HasIndex(ff => new { ff.Name, ff.CompanyId, ff.UserId })
            .IsUnique();

        // Index for querying by flag name (most common query)
        modelBuilder.Entity<FeatureFlag>()
            .HasIndex(ff => ff.Name);

        // Optional relationship to Company
        modelBuilder.Entity<FeatureFlag>()
            .HasOne(ff => ff.Company)
            .WithMany()
            .HasForeignKey(ff => ff.CompanyId)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired(false);

        // Optional relationship to User
        modelBuilder.Entity<FeatureFlag>()
            .HasOne(ff => ff.User)
            .WithMany()
            .HasForeignKey(ff => ff.UserId)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired(false);

        // ========================================
        // Client Telemetry Configurations (B-019, B-020, B-021)
        // Local observability for air-gapped environments
        // Note: No tenant scoping - telemetry is system-wide
        // ========================================

        // ClientAnalyticsEvent indexes
        modelBuilder.Entity<ClientAnalyticsEvent>()
            .HasIndex(e => e.Timestamp);

        modelBuilder.Entity<ClientAnalyticsEvent>()
            .HasIndex(e => new { e.EventType, e.Timestamp });

        modelBuilder.Entity<ClientAnalyticsEvent>()
            .HasIndex(e => e.UserIdHash);

        modelBuilder.Entity<ClientAnalyticsEvent>()
            .HasIndex(e => e.SessionId);

        // ClientError indexes
        modelBuilder.Entity<ClientError>()
            .HasIndex(e => e.Timestamp);

        modelBuilder.Entity<ClientError>()
            .HasIndex(e => new { e.ErrorType, e.Timestamp });

        modelBuilder.Entity<ClientError>()
            .HasIndex(e => e.UserIdHash);

        modelBuilder.Entity<ClientError>()
            .HasIndex(e => e.PageUrl);

        // PerformanceMetric indexes
        modelBuilder.Entity<PerformanceMetric>()
            .HasIndex(m => m.Timestamp);

        modelBuilder.Entity<PerformanceMetric>()
            .HasIndex(m => new { m.MetricName, m.Timestamp });

        modelBuilder.Entity<PerformanceMetric>()
            .HasIndex(m => new { m.MetricName, m.PageUrl });

        modelBuilder.Entity<PerformanceMetric>()
            .HasIndex(m => new { m.MetricName, m.Rating });

        // ========================================
        // Duty Rotation System Configurations
        // ========================================

        // DutyRotation: DateOnly conversion for LastAssignedDate
        modelBuilder.Entity<DutyRotation>()
            .Property(r => r.LastAssignedDate).HasConversion(dateConverter);

        // DutyRotation: tenant query filter
        if (_tenantResolver != null)
        {
            modelBuilder.Entity<DutyRotation>()
                .HasQueryFilter(r => r.CompanyId == _tenantResolver.GetCurrentTenantId());
        }

        // DutyRotation → Company relationship
        modelBuilder.Entity<DutyRotation>()
            .HasOne(r => r.Company)
            .WithMany()
            .HasForeignKey(r => r.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);

        // DutyRotation → Creator relationship
        modelBuilder.Entity<DutyRotation>()
            .HasOne(r => r.Creator)
            .WithMany()
            .HasForeignKey(r => r.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation is optional due to query filters on AppUser

        // DutyRotationEntry → DutyRotation relationship
        modelBuilder.Entity<DutyRotationEntry>()
            .HasOne(e => e.DutyRotation)
            .WithMany(r => r.Entries)
            .HasForeignKey(e => e.DutyRotationId)
            .OnDelete(DeleteBehavior.Cascade);

        // DutyRotationEntry → User relationship
        modelBuilder.Entity<DutyRotationEntry>()
            .HasOne(e => e.User)
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);  // Navigation is optional due to query filters on AppUser

        // DutyRotationEntry index for queue ordering
        modelBuilder.Entity<DutyRotationEntry>()
            .HasIndex(e => new { e.DutyRotationId, e.Position });

        // DutyRotationLog: DateOnly conversion for AssignmentDate
        modelBuilder.Entity<DutyRotationLog>()
            .Property(l => l.AssignmentDate).HasConversion(dateConverter);

        // DutyRotationLog → DutyRotation relationship
        modelBuilder.Entity<DutyRotationLog>()
            .HasOne(l => l.DutyRotation)
            .WithMany(r => r.Logs)
            .HasForeignKey(l => l.DutyRotationId)
            .OnDelete(DeleteBehavior.Cascade);

        // DutyRotationLog → AssignedUser relationship
        modelBuilder.Entity<DutyRotationLog>()
            .HasOne(l => l.AssignedUser)
            .WithMany()
            .HasForeignKey(l => l.AssignedUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // DutyRotationLog → SkippedUser relationship
        modelBuilder.Entity<DutyRotationLog>()
            .HasOne(l => l.SkippedUser)
            .WithMany()
            .HasForeignKey(l => l.SkippedUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // DutyRotationLog → OnDuty relationship
        modelBuilder.Entity<DutyRotationLog>()
            .HasOne(l => l.OnDuty)
            .WithMany()
            .HasForeignKey(l => l.OnDutyId)
            .OnDelete(DeleteBehavior.SetNull)
            .IsRequired(false);

        // DutyRotationLog indexes
        modelBuilder.Entity<DutyRotationLog>()
            .HasIndex(l => new { l.DutyRotationId, l.AssignmentDate });

        // ========================================
        // Vacation Approval Rule Configurations
        // ========================================

        // VacationApprovalRule → Company relationship
        modelBuilder.Entity<VacationApprovalRule>()
            .HasOne(r => r.Company)
            .WithMany()
            .HasForeignKey(r => r.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);

        // VacationApprovalRule → JobType relationship
        modelBuilder.Entity<VacationApprovalRule>()
            .HasOne(r => r.JobType)
            .WithMany()
            .HasForeignKey(r => r.JobTypeId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // VacationApprovalRule → ApproverUser relationship
        modelBuilder.Entity<VacationApprovalRule>()
            .HasOne(r => r.ApproverUser)
            .WithMany()
            .HasForeignKey(r => r.ApproverUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        // Composite index for querying rules by company, job type, and priority
        modelBuilder.Entity<VacationApprovalRule>()
            .HasIndex(r => new { r.CompanyId, r.JobTypeId, r.Priority });

        // ========================================
        // Store Hours & Quick Info Widget
        // ========================================

        // Store relationships (area-scoped, NO query filter — global table like OnDutyTypeConfig)
        modelBuilder.Entity<Store>(entity =>
        {
            entity.HasOne(s => s.Area)
                .WithMany()
                .HasForeignKey(s => s.AreaId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // StoreHoursEntry relationships + TimeOnly converters (reuses existing timeConverter)
        modelBuilder.Entity<StoreHoursEntry>(entity =>
        {
            entity.HasOne(h => h.Store)
                .WithMany(s => s.StoreHoursEntries)
                .HasForeignKey(h => h.StoreId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(h => h.OpenTime).HasConversion(timeConverter);
            entity.Property(h => h.CloseTime).HasConversion(timeConverter);
        });

        // QuickInfoConfig relationships (molecule-scoped, NO query filter — service scopes by moleculeId)
        modelBuilder.Entity<QuickInfoConfig>(entity =>
        {
            entity.HasOne(q => q.Molecule)
                .WithMany()
                .HasForeignKey(q => q.MoleculeId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(q => new { q.MoleculeId, q.IsEnabled });
        });

        // AreaCalendarPalette (2026-04-15): unique per Area, cascade on Area deletion.
        modelBuilder.Entity<AreaCalendarPalette>(b =>
        {
            b.HasIndex(p => p.AreaId).IsUnique();
            b.HasOne(p => p.Area)
                .WithMany()
                .HasForeignKey(p => p.AreaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.Property(p => p.ShiftMorning).HasMaxLength(7);
            b.Property(p => p.ShiftAfternoon).HasMaxLength(7);
            b.Property(p => p.ShiftNight).HasMaxLength(7);
            b.Property(p => p.ShiftHome).HasMaxLength(7);
            b.Property(p => p.OnDuty).HasMaxLength(7);
            b.Property(p => p.Chore).HasMaxLength(7);
            b.Property(p => p.Vacation).HasMaxLength(7);
        });

        // ============================================
        // Justice Analytics (2026-05-03)
        // ============================================
        // JusticeTarget: configurable expected workload per (WorkType, ScopeKind, ScopeId).
        // - Unique on the triple so settings upserts can rely on it.
        // - CompanyId is intentionally optional; the query filter (added above when tenantResolver
        //   is available) handles the "global row visible to every tenant" case.
        // - decimal(7,2) gives us up to 99,999.99 expected items per period (more than enough).
        modelBuilder.Entity<JusticeTarget>(b =>
        {
            b.HasIndex(t => new { t.WorkType, t.ScopeKind, t.ScopeId }).IsUnique();
            b.HasIndex(t => new { t.ScopeKind, t.ScopeId });
            b.Property(t => t.ExpectedCount).HasPrecision(7, 2);
            b.Property(t => t.Note).HasMaxLength(200);
        });

        // Justice indexes on existing tables — added 2026-05-03 to support cross-molecule
        // / cross-area workload aggregation queries.
        // OnDuty is a global table (no CompanyId, no query filter); these indexes support the
        // per-user and date-range aggregations the Justice Service runs.
        modelBuilder.Entity<OnDuty>()
            .HasIndex(od => new { od.Date, od.UserId });
        modelBuilder.Entity<OnDuty>()
            .HasIndex(od => new { od.Date, od.CanceledAt });
        // ShiftInstance has no MoleculeId column (molecule scoping happens via ShiftType.MoleculeId
        // join or via a list of CompanyIds in the molecule). The existing (CompanyId, WorkDate) index
        // already covers the dominant query path. No new ShiftInstance index needed for Phase 1.

        base.OnModelCreating(modelBuilder);
    }

    /// <summary>
    /// Safe DateOnly parser for EF value converter. Returns DateOnly.MinValue on invalid input
    /// instead of throwing FormatException (which would crash on corrupted DB data).
    /// </summary>
    private static DateOnly SafeParseDateOnly(string value)
    {
        return DateOnly.TryParse(value, out var d) ? d : DateOnly.MinValue;
    }

    /// <summary>
    /// Safe TimeOnly parser for EF value converter. Returns TimeOnly.MinValue on invalid input
    /// instead of throwing FormatException (which would crash on corrupted DB data).
    /// </summary>
    private static TimeOnly SafeParseTimeOnly(string value)
    {
        return TimeOnly.TryParse(value, out var t) ? t : TimeOnly.MinValue;
    }
}
