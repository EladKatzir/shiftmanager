using System.Globalization;
using FluentAssertions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// OC-PERF (R161, always on): the On-Call GET evaluated the P0-07 per-target duty rule with one
/// <c>HasGrantWithScopeAsync</c> per (home desk, isSelf) group per held on-call grant key, and each such call read the
/// caller's grant rows and the desk's (Molecule, Area) again: 2 to 5 SQL commands per desk of the shown area (measured
/// before the fix with this class: MoleculeAdmin 52 -> 152 commands for +20 desks, Assigner / Employee / OnDutyManager
/// +40). The rule now asks <see cref="IGrantService.GetCompanyScopeMatchesAsync"/> once per held key.
/// <list type="bullet">
/// <item>the pin: the number of commands of one GET does not depend on the number of desks / people in the area;</item>
/// <item>the batched form answers exactly what one <c>HasGrantWithScopeAsync(companyId, targetUserId)</c> call per request
/// answers, for every persona, every on-call key, every desk (incl. a missing one) and self / non-self targets;</item>
/// <item>the page's picker and chip-removal sets are unchanged (computed against the per-call reference rule).</item>
/// </list>
/// </summary>
public sealed class OnCallRenderQueryBudgetTests : IDisposable
{
    private const int FirstExtraDesk = 1000;
    private const int NoMoleculeDesk = 900;
    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    private static readonly int[] Personas =
    {
        W.PEmployee, W.PLead, W.PBRDirector, W.PMoleculeAdmin, W.PAssigner, W.PTrainee, W.PGroupUser, W.PMil,
        W.PTemplateless, W.POnDutyManager, W.POwner, W.POtherMoleculeAdmin, W.POtherDeskDirector, W.PP2Manager,
        W.PSiblingAssigner, W.PTechAdmin, W.PTechEmployee, W.OnCallEditor, W.AreaViewer
    };

    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        _world.Db.ChangeTracker.Clear();
    }

    /// <summary>Extra desks alternating over Molecule 1 / Molecule 2 (both Area 1), one active person each.</summary>
    private void AddDesks(int count, int firstId = FirstExtraDesk)
    {
        for (var i = 0; i < count; i++)
        {
            var id = firstId + i;
            _world.Db.Companies.Add(new Company
            {
                Id = id,
                Name = string.Create(CultureInfo.InvariantCulture, $"X{id}"),
                Slug = string.Create(CultureInfo.InvariantCulture, $"x{id}"),
                DisplayName = string.Create(CultureInfo.InvariantCulture, $"X{id}"),
                MoleculeId = i % 2 == 0 ? W.Molecule1 : W.Molecule2
            });
            _world.Db.Users.Add(new AppUser
            {
                Id = id,
                CompanyId = id,
                Email = string.Create(CultureInfo.InvariantCulture, $"x{id}@ocperf.test"),
                DisplayName = string.Create(CultureInfo.InvariantCulture, $"X {id}"),
                IsActive = true,
                DoesShifts = true,
                JobTypeId = W.Alhut,
                Rank = MilitaryRank.Seren
            });
        }
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();
    }

    private async Task<int> CommandsOfOneGetAsync(int persona, bool switchOn)
    {
        var counter = new AnnotationQueryCounter();
        using var page = new OnCallPageKit(_world, persona, switchOn: switchOn, interceptor: counter);
        var model = page.Model(W.Area1);
        await model.OnGetAsync();
        return counter.Commands.Count;
    }

    // ---- the pin ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.PMoleculeAdmin, false)]
    [InlineData(W.PMoleculeAdmin, true)]
    [InlineData(W.PAssigner, false)]
    [InlineData(W.POnDutyManager, false)]
    [InlineData(W.PEmployee, false)]
    [InlineData(W.PEmployee, true)]
    [InlineData(W.POtherMoleculeAdmin, false)]
    [InlineData(W.POwner, false)]
    [InlineData(W.PTrainee, false)]
    public async Task OneGet_SendsTheSameNumberOfCommands_WhateverTheNumberOfDesksInTheArea(int persona, bool switchOn)
    {
        await SeedAsync();
        var before = await CommandsOfOneGetAsync(persona, switchOn);

        AddDesks(20);
        var after = await CommandsOfOneGetAsync(persona, switchOn);

        after.Should().Be(before,
            "the per-target duty rule is evaluated with a constant number of queries per held grant key (OC-PERF), " +
            "not once per desk / person on the page");
    }

    [Fact]
    public async Task TheRule_ReadsTheGrantRowsAndTheDesksOncePerHeldKey_WhateverTheNumberOfDesks()
    {
        await SeedAsync();
        AddDesks(20);
        var counter = new AnnotationQueryCounter();
        using var page = new OnCallPageKit(_world, W.PMoleculeAdmin, switchOn: false, interceptor: counter);
        var onDuty = OnDutyServiceOf(page);
        var targets = _world.Db.Users.Select(u => u.Id).ToList();
        var held = 0;
        foreach (var key in new[] { "AssignHakamDuties", "AssignKatzinDuties", "ManageOnDuty", "EditOnCallCalendar" })
            if (await NewGrants().HasGrantAsync(W.PMoleculeAdmin, key))
                held++;
        held.Should().BeGreaterThan(0, "the persona must reach the batched evaluation for this test to mean anything");
        counter.Reset();

        await onDuty.GetManageableUserIdsAsync(W.PMoleculeAdmin, targets);

        // Grants: the AdminAccess probe + the 4 held-key probes + ONE row read per held key (the batch). The batch can stop
        // early once every group is allowed, hence "at most".
        counter.CountFor("Grants").Should().BeLessThanOrEqualTo(1 + 4 + held, "one Grants read per held key, not per desk");
        // Companies: ONE desk-hierarchy read per held key (the batch) + at most one for the caller's hierarchy context.
        counter.CountFor("Companies").Should().BeLessThanOrEqualTo(held + 1, "one Companies read per held key, not per desk");
        counter.Commands.Count.Should().BeLessThan(25);
    }

    // ---- equivalence -----------------------------------------------------------------------------------------------

    public static TheoryData<int> PersonaData()
    {
        var data = new TheoryData<int>();
        foreach (var p in Personas)
            data.Add(p);
        return data;
    }

    [Theory]
    [MemberData(nameof(PersonaData))]
    public async Task TheBatchedCheck_AnswersExactlyWhatOneCallPerRequestAnswers(int persona)
    {
        await SeedAsync();
        AddDesks(6);
        // Extra shapes the template grants do not produce: a desk grant with and without a job type, a self-scoped row,
        // a Project-2 area row, a molecule row in another area.
        _world.Grant(persona, "AssignKatzinDuties", companyId: W.Desk2);
        _world.Grant(persona, "ManageOnDuty");
        _world.Grant(persona, "AssignHakamDuties", areaId: W.Area3);
        _world.Grant(persona, "AssignHakamDuties", moleculeId: W.Molecule7NoJobTypes);
        var typeId = ShiftManager.Data.SeedData.GrantTypeSeed.GetGrantTypes().Single(g => g.Key == "EditOnCallCalendar").Id;
        _world.Db.Grants.Add(new Grant
        {
            UserId = persona, GrantTypeId = typeId, CompanyId = FirstExtraDesk + 1, JobTypeId = W.Text, CanOwn = true
        });
        // M2: a project-scoped row on a non-AdminAccess persona: covers through the caller's own Project (userContext), so it
        // is true for the Project-2 persona and false for the Project-1 ones.
        _world.Grant(persona, "AssignKatzinDuties", projectId: W.Project2);
        // M1: a desk without a molecule (the batched read's `c.Molecule != null` arm), with a desk grant on it.
        if (!_world.Db.Companies.Any(c => c.Id == NoMoleculeDesk))
            _world.Db.Companies.Add(new Company { Id = NoMoleculeDesk, Name = "NoMol", Slug = "nomol", DisplayName = "NoMol", MoleculeId = null });
        _world.Db.Grants.Add(new Grant
        {
            UserId = persona, GrantTypeId = typeId, CompanyId = NoMoleculeDesk, CanOwn = true
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        var desks = _world.Db.Companies.Select(c => c.Id).ToList();
        desks.Add(987654); // not found
        var requests = desks.SelectMany(d => new (int CompanyId, int? TargetUserId)[]
            { (d, persona), (d, W.Alice), (d, null) }).ToList();

        foreach (var key in new[] { "AssignHakamDuties", "AssignKatzinDuties", "ManageOnDuty", "EditOnCallCalendar", "AdminAccess", "NoSuchKey" })
        {
            var batched = await NewGrants().GetCompanyScopeMatchesAsync(persona, key, requests);

            var reference = new HashSet<(int CompanyId, int? TargetUserId)>();
            foreach (var r in requests)
            {
                if (await NewGrants().HasGrantWithScopeAsync(persona, key, companyId: r.CompanyId, targetUserId: r.TargetUserId))
                    reference.Add(r);
            }

            batched.Should().BeEquivalentTo(reference, $"persona {persona}, key {key}");
        }
    }

    [Theory]
    [MemberData(nameof(PersonaData))]
    public async Task ThePagesPeopleSets_EqualThePerCallReferenceRule(int persona)
    {
        await SeedAsync();
        AddDesks(10);
        _world.Grant(persona, "EditOnCallCalendar"); // self-scoped: covers only the persona's own duties
        using var page = new OnCallPageKit(_world, persona, switchOn: false);
        var targets = _world.Db.Users.Select(u => u.Id).ToList();
        targets.Add(987654); // deleted user

        var actual = await OnDutyServiceOf(page).GetManageableUserIdsAsync(persona, targets);

        (await ReferenceRuleAsync(persona, targets)).Should().BeEquivalentTo(actual);
    }

    /// <summary>The P0-07 rule as it was written before OC-PERF: one HasGrantWithScopeAsync per target per held key.</summary>
    private async Task<HashSet<int>> ReferenceRuleAsync(int actor, IEnumerable<int> targetIds)
    {
        var grants = NewGrants();
        var allowed = new HashSet<int>();
        var targets = targetIds.Where(id => id > 0).Distinct().ToList();
        if (await grants.HasGrantAsync(actor, "AdminAccess"))
            return targets.ToHashSet();
        var held = new List<string>();
        foreach (var key in new[] { "AssignHakamDuties", "AssignKatzinDuties", "ManageOnDuty", "EditOnCallCalendar" })
            if (await grants.HasGrantAsync(actor, key))
                held.Add(key);
        var desks = _world.Db.Users.Where(u => targets.Contains(u.Id)).ToDictionary(u => u.Id, u => u.CompanyId);
        foreach (var t in targets)
        {
            if (!desks.TryGetValue(t, out var desk) || desk <= 0)
                continue;
            foreach (var key in held)
            {
                if (await grants.HasGrantWithScopeAsync(actor, key, companyId: desk, targetUserId: t))
                {
                    allowed.Add(t);
                    break;
                }
            }
        }
        return allowed;
    }

    private GrantService NewGrants() =>
        new(_world.Db, new HierarchyService(_world.Db), Mock.Of<IAuditLogService>());

    private static OnDutyService OnDutyServiceOf(OnCallPageKit page) =>
        new(page.Db, new ChoresPageHarness.FixedAccessor { HttpContext = page.Http }, Mock.Of<IDirectorService>(), page.Grants,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OnDutyService>.Instance, Mock.Of<IFeatureFlagService>(),
            Mock.Of<IBusyService>());
}
