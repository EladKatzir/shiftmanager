using FluentAssertions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// LEG-03: <see cref="LegacyTextEntryRemovability"/> — the ONE rule that says whether the viewer may remove a person note
/// (type B), extracted from the Chores grid and now asked by every calendar and by the LegacyNote endpoint. It mirrors
/// <c>DeleteTextEntry</c> in that endpoint's own order: the note permission first (without it nothing else is asked), then
/// the row's owner, then the note's author, then an assign-tier grant for the row user's desk.
/// </summary>
public sealed class LegacyTextEntryRemovabilityTests
{
    private const int Me = 7, Other = 8, Stranger = 9;

    private static (Mock<IGrantService> Grants, Mock<ICalendarTextEntryService> Notes) Make(bool notePermission = true)
    {
        var grants = new Mock<IGrantService>(MockBehavior.Strict);
        grants.Setup(g => g.HasCalendarNotePermissionAsync(Me)).ReturnsAsync(notePermission);
        var notes = new Mock<ICalendarTextEntryService>(MockBehavior.Strict);
        return (grants, notes);
    }

    private static Task<IReadOnlyList<bool>> ComputeAsync(Mock<IGrantService> grants, Mock<ICalendarTextEntryService> notes,
        IReadOnlyCollection<LegacyTextEntryFact> facts, IReadOnlyDictionary<int, int>? companies = null) =>
        LegacyTextEntryRemovability.ComputeAsync(grants.Object, notes.Object, Me, facts,
            companies ?? new Dictionary<int, int> { [Me] = 1, [Other] = 1, [Stranger] = 2 });

    [Fact]
    public async Task NoFacts_NothingIsAsked()
    {
        var (grants, notes) = Make();

        var result = await ComputeAsync(grants, notes, Array.Empty<LegacyTextEntryFact>());

        result.Should().BeEmpty();
        grants.VerifyNoOtherCalls();
        notes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task WithoutTheNotePermission_EveryEntryIsRefused_AndNothingElseIsAsked()
    {
        var (grants, notes) = Make(notePermission: false);

        // even the viewer's own row and own note: DeleteTextEntry answers 403 before it looks at either
        var result = await ComputeAsync(grants, notes, new[]
        {
            new LegacyTextEntryFact(1, Me, Me), new LegacyTextEntryFact(2, Other), new LegacyTextEntryFact(3, null)
        });

        result.Should().Equal(false, false, false);
        grants.Verify(g => g.HasCalendarNotePermissionAsync(Me), Times.Once);
        grants.VerifyNoOtherCalls();
        notes.VerifyNoOtherCalls();   // no author lookup for a viewer who is refused anyway
    }

    [Fact]
    public async Task TheViewersOwnRow_IsRemovable_WithoutTheAssignCheck()
    {
        var (grants, notes) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Other });

        var result = await ComputeAsync(grants, notes, new[] { new LegacyTextEntryFact(1, Me) });

        result.Should().Equal(true);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task TheAuthor_IsRemovable_FromTheFactItself_WithoutAnAuthorLookup()
    {
        var (grants, notes) = Make();

        var result = await ComputeAsync(grants, notes, new[] { new LegacyTextEntryFact(1, Other, AuthorUserId: Me) });

        result.Should().Equal(true);
        notes.Verify(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>()), Times.Never);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task TheAuthor_IsRemovable_WhenTheServiceNamesThemAsTheAuthor()
    {
        var (grants, notes) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Me, [2] = Other });

        var result = await ComputeAsync(grants, notes, new[] { new LegacyTextEntryFact(1, Other), new LegacyTextEntryFact(2, Other) },
            new Dictionary<int, int>());   // no company known: only ownership can grant it

        result.Should().Equal(true, false);
    }

    [Fact]
    public async Task OnlyTheEntriesWithoutAKnownAuthor_AreLookedUp()
    {
        var (grants, notes) = Make();
        IEnumerable<int>? asked = null;
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>()))
            .Callback<IEnumerable<int>>(ids => asked = ids.ToList())
            .ReturnsAsync(new Dictionary<int, int>());

        await ComputeAsync(grants, notes, new[]
        {
            new LegacyTextEntryFact(1, Other, AuthorUserId: Other), new LegacyTextEntryFact(2, Other), new LegacyTextEntryFact(3, Other)
        }, new Dictionary<int, int>());

        asked.Should().BeEquivalentTo(new[] { 2, 3 });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherUsersRow_FollowsTheAssignTierOfThatUsersDesk(bool assignTier)
    {
        var (grants, notes) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Other });
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 2)).ReturnsAsync(assignTier);

        var result = await ComputeAsync(grants, notes, new[] { new LegacyTextEntryFact(1, Stranger) });

        result.Should().Equal(assignTier);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 2), Times.Once);
    }

    [Fact]
    public async Task ARowUserWhoseDeskIsUnknown_IsRefused_AndTheAssignCheckIsNotAsked()
    {
        var (grants, notes) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Other });

        var result = await ComputeAsync(grants, notes, new[] { new LegacyTextEntryFact(1, 99) });

        result.Should().Equal(false);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task ARowThatIsNoPersonsRow_IsRefused()
    {
        var (grants, notes) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int> { [1] = Me });

        // even the viewer's own note: with no row user there is nothing the delete could be anchored to
        var result = await ComputeAsync(grants, notes, new[] { new LegacyTextEntryFact(1, null) });

        result.Should().Equal(false);
    }

    [Fact]
    public async Task TheAssignTierIsAskedOncePerDesk_AndTheResultsKeepTheOrderOfTheFacts()
    {
        var (grants, notes) = Make();
        notes.Setup(n => n.GetAuthorIdsAsync(It.IsAny<IEnumerable<int>>())).ReturnsAsync(new Dictionary<int, int>());
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 1)).ReturnsAsync(false);
        grants.Setup(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 2)).ReturnsAsync(true);

        var result = await ComputeAsync(grants, notes, new[]
        {
            new LegacyTextEntryFact(1, Stranger), new LegacyTextEntryFact(2, Other), new LegacyTextEntryFact(3, Stranger),
            new LegacyTextEntryFact(4, Other), new LegacyTextEntryFact(5, Me)
        });

        result.Should().Equal(true, false, true, false, true);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 2), Times.Once);
        grants.Verify(g => g.HasCalendarAssignPermissionForCompanyAsync(Me, 1), Times.Once);
    }

    // ---- the desk of a row's user: the lookup DeleteTextEntry makes ---------------------------------------------------------

    [Fact]
    public async Task TheRowCompanies_IncludeInactiveUsers_AndSkipUnknownOnes()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        f.Db.Users.AddRange(
            new AppUser { Id = 21, DisplayName = "Active", Email = "active@leg03.test", CompanyId = 1, IsActive = true },
            new AppUser { Id = 22, DisplayName = "Gone", Email = "gone@leg03.test", CompanyId = 2, IsActive = false });
        await f.Db.SaveChangesAsync();

        var result = await LegacyTextEntryRemovability.LoadRowCompaniesAsync(f.Db, new[] { 21, 22, 22, 99 });

        result.Should().BeEquivalentTo(new Dictionary<int, int> { [21] = 1, [22] = 2 },
            "DeleteTextEntry takes the row user's desk with no IsActive filter, and an unknown user has none");
    }

    [Fact]
    public async Task TheRowCompanies_OfNoUsers_AreEmpty()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();

        (await LegacyTextEntryRemovability.LoadRowCompaniesAsync(f.Db, Array.Empty<int>())).Should().BeEmpty();
    }
}
