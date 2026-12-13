using System.Globalization;
using FluentAssertions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// SEC-1 fix round 1 (review m1): ORDER in <c>GET LegacyNote?type=B</c>. The display rule (<c>LegacyTextEntryScope.IsDisplayedInAsync</c>)
/// asks the anchor validator, which does more work for an inactive or job-type-less member than for an unknown id. For a Team
/// projection the gate therefore runs BEFORE it, so a hidden person never reaches the validator; the answers do not change (the
/// existing 404 matrix and <see cref="TeamProjectionReadGateTests"/> pin them). The validator in the endpoint bundle is a STRICT
/// mock forwarding to the real one.
/// </summary>
public sealed class TeamProjectionLegacyNoteOrderTests : IAsyncLifetime
{
    private const int TeamViewer = W.POtherDeskDirector;
    private const int DeskMember = W.PEmployee;

    private H _h = null!;
    private readonly Dictionary<int, int> _entryOf = new();

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        foreach (var person in new[] { W.Alice, W.Carol, W.Ina, W.Rina })
        {
            var entry = new CalendarTextEntry
            {
                UserId = person, Date = W.D, Text = "LEGACY-SECRET-" + person, CompanyId = W.HomeDeskOf(person), CreatedByUserId = W.Carol,
                CreatedAt = new DateTime(2026, 12, 12, 9, 30, 0, DateTimeKind.Utc), EntryType = CalendarTextEntryType.QuickEntry
            };
            _h.World.Db.CalendarTextEntries.Add(entry);
            _h.World.Db.SaveChanges();
            _h.World.Db.ChangeTracker.Clear();
            _entryOf[person] = entry.Id;
        }
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private async Task<(int Status, Mock<ICalendarAnchorValidator> Validator)> GetAsync(int viewer, int person)
    {
        Mock<ICalendarAnchorValidator>? validator = null;
        var result = await _h.GetAsync(viewer,
            "?type=B&id=" + _entryOf[person].ToString(CultureInfo.InvariantCulture) + "&scope=overview%3A1",
            s =>
            {
                validator = new Mock<ICalendarAnchorValidator>(MockBehavior.Strict);
                validator.Setup(v => v.ValidateAsync(It.IsAny<CellAnchor>())).Returns<CellAnchor>(s.Validator.ValidateAsync);
                return LegacyNoteTypeBEndpointTests.Make(new AnnotationEndpointServices(s.Feature, s.Resolver, s.Authorizer,
                    validator.Object, s.Annotations, s.Notifications, s.Audit, s.TeamRoster, s.Db, s.Localizer, s.Logger));
            },
            p => p.OnGetAsync());
        return (H.StatusOf(result), validator!);
    }

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    public async Task ForAHiddenMember_TheValidatorIsNeverAsked_AndTheAnswerIs404(int hidden)
    {
        var (status, validator) = await GetAsync(TeamViewer, hidden);

        status.Should().Be(404);
        validator.Verify(v => v.ValidateAsync(It.IsAny<CellAnchor>()), Times.Never);
    }

    [Theory]
    [InlineData(W.Alice)]
    [InlineData(W.Carol)]
    public async Task ForAListedMember_TheValidatorIsStillAsked_AndTheNoteIsRead(int listed)
    {
        var (status, validator) = await GetAsync(TeamViewer, listed);

        status.Should().Be(200);
        validator.Verify(v => v.ValidateAsync(It.IsAny<CellAnchor>()), Times.AtLeastOnce);
    }

    [Theory]
    [InlineData(W.Ina)]
    [InlineData(W.Rina)]
    public async Task OutsideATeamProjection_TheValidatorIsAskedAsBefore_AndTheDesksOwnViewerReadsTheNote(int member)
    {
        var (status, validator) = await GetAsync(DeskMember, member);

        status.Should().Be(200);
        validator.Verify(v => v.ValidateAsync(It.IsAny<CellAnchor>()), Times.AtLeastOnce);
    }
}
