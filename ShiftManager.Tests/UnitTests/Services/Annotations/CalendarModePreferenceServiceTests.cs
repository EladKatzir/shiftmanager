using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShiftManager.Data;
using ShiftManager.Models.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Services.Annotations;

/// <summary>
/// FND-06: <see cref="CalendarModePreferenceService"/> stores the interaction mode (Regular / Quick Entry / Free Text) a
/// user last chose, per user and per CALENDAR (PDR-13, D22, AC 2). The key is the calendar's CalendarKey — the scope key
/// without its tab part, so All, every tab and both Shifts views share one mode — or the mode-only key
/// <c>team:{desk}</c> for the Team page (Regular | Quick Entry only).
///
/// <para>Real SQLite (<see cref="CalendarAnnotationWorld"/>, the schema FND-02 created): the unique index
/// (UserId, CalendarKey) is what makes "one row per user and calendar" and the first-write race observable. Every
/// operation runs on a fresh context, like separate requests.</para>
/// </summary>
public sealed class CalendarModePreferenceServiceTests : IDisposable
{
    private static readonly JsonSerializerOptions CamelCaseEnums = new() { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    private readonly W _world = W.Create();
    private readonly TickingTime _clock = new();

    public void Dispose() => _world.Dispose();

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private async Task<CalendarInteractionMode> GetAsync(int userId, string key)
    {
        using var db = new AppDbContext(_world.Options);
        return await new CalendarModePreferenceService(db, _clock).GetAsync(userId, key);
    }

    private async Task SetAsync(int userId, string key, CalendarInteractionMode mode)
    {
        using var db = new AppDbContext(_world.Options);
        await new CalendarModePreferenceService(db, _clock).SetAsync(userId, key, mode);
    }

    private async Task<List<UserCalendarModePreference>> RowsAsync(int? userId = null)
    {
        using var db = new AppDbContext(_world.Options);
        return await db.UserCalendarModePreferences.AsNoTracking()
            .Where(p => userId == null || p.UserId == userId)
            .OrderBy(p => p.UserId).ThenBy(p => p.CalendarKey)
            .ToListAsync();
    }

    // ---- default, round trip ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1:1")]
    [InlineData("shifts:6:tech")]
    [InlineData("chores:1")]
    [InlineData("onduty:1")]
    [InlineData("overview:1")]
    [InlineData("team:1")]
    public async Task NothingStored_ReadsRegular(string key)
    {
        (await GetAsync(W.Alice, key)).Should().Be(CalendarInteractionMode.Regular);
        (await RowsAsync()).Should().BeEmpty("reading never writes");
    }

    [Theory]
    [InlineData("shifts:1:1", CalendarInteractionMode.Regular)]
    [InlineData("shifts:1:1", CalendarInteractionMode.QuickEntry)]
    [InlineData("shifts:1:1", CalendarInteractionMode.FreeText)]
    [InlineData("shifts:6:tech", CalendarInteractionMode.FreeText)]
    [InlineData("chores:1", CalendarInteractionMode.FreeText)]
    [InlineData("onduty:1", CalendarInteractionMode.QuickEntry)]
    [InlineData("overview:1", CalendarInteractionMode.FreeText)]
    [InlineData("team:1", CalendarInteractionMode.Regular)]
    [InlineData("team:1", CalendarInteractionMode.QuickEntry)]
    public async Task ASetMode_ReadsBack(string key, CalendarInteractionMode mode)
    {
        await SetAsync(W.Alice, key, mode);

        (await GetAsync(W.Alice, key)).Should().Be(mode);
        var row = (await RowsAsync(W.Alice)).Should().ContainSingle().Subject;
        row.CalendarKey.Should().Be(key);
        row.Mode.Should().Be(mode);
    }

    [Fact]
    public async Task TheLastWriteWins_AndTheRowIsKeptOnce()
    {
        await SetAsync(W.Alice, "chores:1", CalendarInteractionMode.QuickEntry);
        var first = (await RowsAsync(W.Alice)).Single();
        _clock.Advance(TimeSpan.FromMinutes(5));

        await SetAsync(W.Alice, "chores:1", CalendarInteractionMode.FreeText);
        await SetAsync(W.Alice, "chores:1", CalendarInteractionMode.Regular);

        (await GetAsync(W.Alice, "chores:1")).Should().Be(CalendarInteractionMode.Regular);
        var rows = await RowsAsync(W.Alice);
        var row = rows.Should().ContainSingle("one row per (user, calendar) — the update reuses it").Subject;
        row.Id.Should().Be(first.Id);
        row.UpdatedAt.Should().Be(_clock.GetUtcNow().UtcDateTime, "UpdatedAt follows every write");
        row.UpdatedAt.Should().BeAfter(first.UpdatedAt);
    }

    [Fact]
    public async Task SettingTheSameModeAgain_StillRefreshesUpdatedAt_AndKeepsOneRow()
    {
        await SetAsync(W.Alice, "overview:1", CalendarInteractionMode.FreeText);
        _clock.Advance(TimeSpan.FromHours(1));

        await SetAsync(W.Alice, "overview:1", CalendarInteractionMode.FreeText);

        var row = (await RowsAsync(W.Alice)).Should().ContainSingle().Subject;
        row.Mode.Should().Be(CalendarInteractionMode.FreeText);
        row.UpdatedAt.Should().Be(_clock.GetUtcNow().UtcDateTime);
    }

    // ---- isolation -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EachCalendar_KeepsItsOwnMode()
    {
        await SetAsync(W.Alice, "shifts:1:1", CalendarInteractionMode.FreeText);

        // happy path of the brief: shifts:1:1 is Free Text, the other job type of the molecule is still Regular
        (await GetAsync(W.Alice, "shifts:1:2")).Should().Be(CalendarInteractionMode.Regular);
        (await GetAsync(W.Alice, "shifts:2:1")).Should().Be(CalendarInteractionMode.Regular, "another molecule");
        (await GetAsync(W.Alice, "shifts:6:tech")).Should().Be(CalendarInteractionMode.Regular);
        (await GetAsync(W.Alice, "chores:1")).Should().Be(CalendarInteractionMode.Regular);
        (await GetAsync(W.Alice, "onduty:1")).Should().Be(CalendarInteractionMode.Regular);
        (await GetAsync(W.Alice, "overview:1")).Should().Be(CalendarInteractionMode.Regular);
        (await GetAsync(W.Alice, "team:1")).Should().Be(CalendarInteractionMode.Regular);
    }

    [Fact]
    public async Task EveryCalendarKind_StoresADifferentModeIndependently()
    {
        await SetAsync(W.Alice, "shifts:1:1", CalendarInteractionMode.FreeText);
        await SetAsync(W.Alice, "chores:1", CalendarInteractionMode.QuickEntry);
        await SetAsync(W.Alice, "onduty:1", CalendarInteractionMode.FreeText);
        await SetAsync(W.Alice, "overview:1", CalendarInteractionMode.QuickEntry);
        await SetAsync(W.Alice, "team:1", CalendarInteractionMode.Regular);

        (await GetAsync(W.Alice, "shifts:1:1")).Should().Be(CalendarInteractionMode.FreeText);
        (await GetAsync(W.Alice, "chores:1")).Should().Be(CalendarInteractionMode.QuickEntry);
        (await GetAsync(W.Alice, "onduty:1")).Should().Be(CalendarInteractionMode.FreeText);
        (await GetAsync(W.Alice, "overview:1")).Should().Be(CalendarInteractionMode.QuickEntry);
        (await GetAsync(W.Alice, "team:1")).Should().Be(CalendarInteractionMode.Regular);
        (await RowsAsync(W.Alice)).Should().HaveCount(5);
    }

    [Fact]
    public async Task TeamOfADesk_IsNotTheOverviewOfThatDesk()
    {
        // The same desk id: Team keeps its own mode-only key, so a Quick Entry toggle on Team does not turn the
        // Overview's mode.
        await SetAsync(W.Alice, "team:1", CalendarInteractionMode.QuickEntry);

        (await GetAsync(W.Alice, "overview:1")).Should().Be(CalendarInteractionMode.Regular);

        await SetAsync(W.Alice, "overview:1", CalendarInteractionMode.FreeText);
        (await GetAsync(W.Alice, "team:1")).Should().Be(CalendarInteractionMode.QuickEntry);
        (await GetAsync(W.Alice, "team:2")).Should().Be(CalendarInteractionMode.Regular, "another desk's Team");
    }

    [Fact]
    public async Task TwoUsers_AreIsolated()
    {
        await SetAsync(W.Alice, "chores:1", CalendarInteractionMode.FreeText);
        await SetAsync(W.Bob, "chores:1", CalendarInteractionMode.QuickEntry);
        await SetAsync(W.Alice, "team:1", CalendarInteractionMode.QuickEntry);

        (await GetAsync(W.Alice, "chores:1")).Should().Be(CalendarInteractionMode.FreeText);
        (await GetAsync(W.Bob, "chores:1")).Should().Be(CalendarInteractionMode.QuickEntry);
        (await GetAsync(W.Bob, "team:1")).Should().Be(CalendarInteractionMode.Regular);
        (await GetAsync(W.Carol, "chores:1")).Should().Be(CalendarInteractionMode.Regular);

        await SetAsync(W.Bob, "chores:1", CalendarInteractionMode.Regular);
        (await GetAsync(W.Alice, "chores:1")).Should().Be(CalendarInteractionMode.FreeText, "Bob's write never touches Alice's row");
    }

    // ---- PDR-13: tabs and views collapse to the calendar ----------------------------------------------------------

    [Fact]
    public async Task ByShiftAndByPerson_ShareTheCalendarKey()
    {
        // Both views of the Shifts calendar (By Shift / By Person) and both of its levels have the same CalendarKey,
        // which is the key the page asks for.
        CalendarRef.Shifts(W.Molecule1, W.Alhut).CalendarKey.Should().Be("shifts:1:1");
        CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo).CalendarKey.Should().Be("shifts:1:1");

        await SetAsync(W.Alice, CalendarRef.Shifts(W.Molecule1, W.Alhut).CalendarKey, CalendarInteractionMode.FreeText);

        (await GetAsync(W.Alice, CalendarRef.Shifts(W.Molecule1, W.Alhut).CalendarKey)).Should().Be(CalendarInteractionMode.FreeText);
        (await GetAsync(W.Alice, CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo).CalendarKey)).Should().Be(CalendarInteractionMode.FreeText);
    }

    [Fact]
    public async Task ATabScope_IsStoredAndReadAsItsCalendar()
    {
        await SetAsync(W.Alice, "shifts:1:1:tab2", CalendarInteractionMode.FreeText);

        // stored as the calendar ...
        var row = (await RowsAsync(W.Alice)).Should().ContainSingle().Subject;
        row.CalendarKey.Should().Be("shifts:1:1");
        row.Mode.Should().Be(CalendarInteractionMode.FreeText);

        // ... and read back on All, on every tab (also one that never set it, an inactive one and a missing one) and
        // by the plain calendar key
        (await GetAsync(W.Alice, "shifts:1:1")).Should().Be(CalendarInteractionMode.FreeText);
        (await GetAsync(W.Alice, "shifts:1:1:tab1")).Should().Be(CalendarInteractionMode.FreeText);
        (await GetAsync(W.Alice, "shifts:1:1:tab2")).Should().Be(CalendarInteractionMode.FreeText);
        (await GetAsync(W.Alice, "shifts:1:1:tab3")).Should().Be(CalendarInteractionMode.FreeText);
        (await GetAsync(W.Alice, "shifts:1:1:tab99")).Should().Be(CalendarInteractionMode.FreeText);

        // the sibling job type of the molecule is another calendar
        (await GetAsync(W.Alice, "shifts:1:2")).Should().Be(CalendarInteractionMode.Regular);
        (await GetAsync(W.Alice, "shifts:1:2:tab4")).Should().Be(CalendarInteractionMode.Regular);
    }

    [Fact]
    public async Task ASetOnAnotherTab_UpdatesTheSameRow()
    {
        await SetAsync(W.Alice, "shifts:1:1:tab1", CalendarInteractionMode.FreeText);
        await SetAsync(W.Alice, "shifts:1:1", CalendarInteractionMode.QuickEntry);
        await SetAsync(W.Alice, "shifts:1:1:tab2", CalendarInteractionMode.Regular);

        (await RowsAsync(W.Alice)).Should().ContainSingle().Which.Mode.Should().Be(CalendarInteractionMode.Regular);
    }

    [Fact]
    public async Task TheTechCalendar_CollapsesItsTabToo()
    {
        await SetAsync(W.Alice, "shifts:6:tech:tab5", CalendarInteractionMode.QuickEntry);

        (await GetAsync(W.Alice, "shifts:6:tech")).Should().Be(CalendarInteractionMode.QuickEntry);
        (await RowsAsync(W.Alice)).Should().ContainSingle().Which.CalendarKey.Should().Be("shifts:6:tech");
    }

    // ---- Team: Regular | Quick Entry only --------------------------------------------------------------------------

    [Fact]
    public async Task TeamStoresRegularAndQuickEntryOnly()
    {
        await SetAsync(W.Alice, "team:1", CalendarInteractionMode.QuickEntry);
        await SetAsync(W.Alice, "team:1", CalendarInteractionMode.Regular);

        var act = () => SetAsync(W.Alice, "team:1", CalendarInteractionMode.FreeText);

        var failure = await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        failure.Which.ParamName.Should().Be("mode");
        (await GetAsync(W.Alice, "team:1")).Should().Be(CalendarInteractionMode.Regular, "the refused write changed nothing");
        (await RowsAsync(W.Alice)).Should().ContainSingle();
    }

    [Fact]
    public async Task ARefusedFreeTextOnTeam_StoresNoRowAtAll()
    {
        var act = () => SetAsync(W.Alice, "team:7", CalendarInteractionMode.FreeText);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        (await RowsAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("shifts:1:1")]
    [InlineData("chores:1")]
    [InlineData("onduty:1")]
    [InlineData("overview:1")]
    public async Task EveryAnnotationCalendar_AcceptsAllThreeModes(string key)
    {
        foreach (var mode in new[] { CalendarInteractionMode.QuickEntry, CalendarInteractionMode.FreeText, CalendarInteractionMode.Regular })
        {
            await SetAsync(W.Alice, key, mode);
            (await GetAsync(W.Alice, key)).Should().Be(mode);
        }
    }

    // ---- concurrency -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ACompetingFirstInsert_DoesNotFail_AndTheLaterWriteWins()
    {
        // Two requests of one user both find no row. The competing one inserts between this request's "no row to
        // update" and its own insert, so the insert hits the unique index (UserId, CalendarKey). A preference needs no
        // conflict resolution: this write falls back to an update and wins.
        var interceptor = new BeforeFirstSaveInterceptor(() =>
        {
            using var other = new AppDbContext(_world.Options);
            other.UserCalendarModePreferences.Add(new UserCalendarModePreference
            {
                UserId = W.Alice,
                CalendarKey = "chores:1",
                Mode = CalendarInteractionMode.QuickEntry,
                UpdatedAt = _clock.GetUtcNow().UtcDateTime
            });
            other.SaveChanges();
        });
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_world.Connection).AddInterceptors(interceptor).Options;
        _clock.Advance(TimeSpan.FromMinutes(1));

        using (var db = new AppDbContext(options))
        {
            await new CalendarModePreferenceService(db, _clock).SetAsync(W.Alice, "chores:1", CalendarInteractionMode.FreeText);

            db.ChangeTracker.Entries().Should().BeEmpty("the failed insert must not stay tracked and poison the caller's next SaveChanges");
        }

        interceptor.Fired.Should().BeTrue("the test must really have raced the insert");
        var row = (await RowsAsync(W.Alice)).Should().ContainSingle().Subject;
        row.Mode.Should().Be(CalendarInteractionMode.FreeText);
        row.UpdatedAt.Should().Be(_clock.GetUtcNow().UtcDateTime);
    }

    // ---- failures are not swallowed --------------------------------------------------------------------------------

    [Fact]
    public async Task AWriteThatFailsForAnotherReasonThanARace_IsNotSwallowed()
    {
        // A real database with enforced foreign keys: an unknown user cannot own a row. The insert fails, no row exists
        // to fall back on, so the original failure must surface.
        await using var fixture = await SqliteDbContextFixture.CreateAsync();
        await fixture.Db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON");
        var service = new CalendarModePreferenceService(fixture.Db, _clock);

        var act = () => service.SetAsync(99999, "chores:1", CalendarInteractionMode.FreeText);

        await act.Should().ThrowAsync<DbUpdateException>();
        fixture.Db.ChangeTracker.Entries().Should().BeEmpty();
        (await fixture.Db.UserCalendarModePreferences.CountAsync()).Should().Be(0);
    }

    // ---- stored garbage never escapes ------------------------------------------------------------------------------

    [Theory]
    [InlineData("team:1", 2)]       // Free Text can never be a Team mode
    [InlineData("chores:1", 7)]     // not a defined mode
    [InlineData("chores:1", -1)]
    public async Task AStoredModeThatIsNotAvailable_ReadsAsRegular(string key, int storedMode)
    {
        await _world.Db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO UserCalendarModePreferences (UserId, CalendarKey, Mode, UpdatedAt) VALUES ({W.Alice}, {key}, {storedMode}, '2026-12-13 00:00:00')");

        (await GetAsync(W.Alice, key)).Should().Be(CalendarInteractionMode.Regular);
    }

    // ---- invalid input ---------------------------------------------------------------------------------------------

    public static TheoryData<string?> MalformedKeys => new()
    {
        null, "", " ", "garbage", "shifts", "shifts:1", "shifts:01:1", "shifts:1:0", "shifts:1:1:tab", "shifts:1:1:tab0",
        "shifts:1:1:tab01", "shifts:1:1:tab1:tab2", "shifts:1:1 ", " shifts:1:1", "SHIFTS:1:1", "shifts:1:1\n",
        "shifts:1:Tech", "chores:1:1", "overview:0", "onduty:-1", "onduty:99999999999",
        "team", "team:", "team:0", "team:01", "team:-1", "team:abc", "team:1:2", "team:1 ", " team:1", "TEAM:1",
        "team:2147483648", "team:١"   // an Arabic-Indic digit is not an ASCII digit
    };

    [Theory]
    [MemberData(nameof(MalformedKeys))]
    public async Task AMalformedKey_IsRefused_ByGetSetAndNormalize(string? key)
    {
        var get = () => GetAsync(W.Alice, key!);
        var set = () => SetAsync(W.Alice, key!, CalendarInteractionMode.QuickEntry);

        await get.Should().ThrowAsync<ArgumentException>();
        await set.Should().ThrowAsync<ArgumentException>();
        (await RowsAsync()).Should().BeEmpty();
        CalendarModePreferenceService.TryNormalizeKey(key, out var normalized).Should().BeFalse();
        normalized.Should().BeNull();
        var normalize = () => CalendarModePreferenceService.NormalizeKey(key!);
        normalize.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(3)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public async Task AnUndefinedMode_IsRefused(int value)
    {
        var act = () => SetAsync(W.Alice, "chores:1", (CalendarInteractionMode)value);

        var failure = await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        failure.Which.ParamName.Should().Be("mode");
        (await RowsAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task ANonPositiveUserId_IsRefused(int userId)
    {
        var get = () => GetAsync(userId, "chores:1");
        var set = () => SetAsync(userId, "chores:1", CalendarInteractionMode.QuickEntry);

        await get.Should().ThrowAsync<ArgumentOutOfRangeException>();
        await set.Should().ThrowAsync<ArgumentOutOfRangeException>();
        (await RowsAsync()).Should().BeEmpty();
    }

    // ---- NormalizeKey ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1:1", "shifts:1:1")]
    [InlineData("shifts:1:1:tab2", "shifts:1:1")]
    [InlineData("shifts:12:34:tab56", "shifts:12:34")]
    [InlineData("shifts:6:tech", "shifts:6:tech")]
    [InlineData("shifts:6:tech:tab5", "shifts:6:tech")]
    [InlineData("chores:3", "chores:3")]
    [InlineData("onduty:2", "onduty:2")]
    [InlineData("overview:9", "overview:9")]
    [InlineData("team:1", "team:1")]
    [InlineData("team:2147483647", "team:2147483647")]
    public void NormalizeKey_CollapsesATabScopeToItsCalendar_AndKeepsEverythingElse(string input, string expected)
    {
        CalendarModePreferenceService.NormalizeKey(input).Should().Be(expected);
        CalendarModePreferenceService.TryNormalizeKey(input, out var normalized).Should().BeTrue();
        normalized.Should().Be(expected);
        CalendarModePreferenceService.NormalizeKey(expected).Should().Be(expected, "normalizing is idempotent");
    }

    [Fact]
    public void NormalizeKey_AgreesWithTheCalendarKeyOfEveryCalendarRef()
    {
        var refs = new[]
        {
            CalendarRef.Shifts(1, 1), CalendarRef.Shifts(1, 1, 2), CalendarRef.Shifts(6, null), CalendarRef.Shifts(6, null, 5),
            CalendarRef.Chores(1), CalendarRef.OnDuty(1), CalendarRef.Overview(1)
        };

        foreach (var calendar in refs)
            CalendarModePreferenceService.NormalizeKey(calendar.ScopeKey).Should().Be(calendar.CalendarKey, calendar.ScopeKey);
    }

    [Fact]
    public void TheLongestPossibleKey_FitsTheColumn()
    {
        // UserCalendarModePreference.CalendarKey is MaxLength(48); SQLite does not enforce it, so pin it here.
        var longest = new[]
        {
            CalendarModePreferenceService.NormalizeKey(CalendarRef.Shifts(int.MaxValue, int.MaxValue, int.MaxValue).ScopeKey),
            CalendarModePreferenceService.NormalizeKey(CalendarRef.Shifts(int.MaxValue, null, int.MaxValue).ScopeKey),
            CalendarModePreferenceService.NormalizeKey(CalendarRef.Chores(int.MaxValue).ScopeKey),
            CalendarModePreferenceService.NormalizeKey(CalendarRef.Overview(int.MaxValue).ScopeKey),
            CalendarModePreferenceService.NormalizeKey(string.Create(CultureInfo.InvariantCulture, $"team:{int.MaxValue}"))
        };

        longest.Should().OnlyContain(key => key.Length <= 48);
    }

    [Theory]
    [InlineData("team:1", true)]
    [InlineData("team:2147483647", true)]
    [InlineData("shifts:1:1", false)]
    [InlineData("overview:1", false)]
    public void IsTeamKey_SeparatesTheModeOnlyKeyFromTheCalendars(string key, bool expected)
    {
        CalendarModePreferenceService.IsTeamKey(key).Should().Be(expected);
    }

    // ---- availability ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("shifts:1:1", CalendarInteractionMode.Regular, true)]
    [InlineData("shifts:1:1:tab2", CalendarInteractionMode.FreeText, true)]
    [InlineData("chores:1", CalendarInteractionMode.QuickEntry, true)]
    [InlineData("onduty:1", CalendarInteractionMode.FreeText, true)]
    [InlineData("overview:1", CalendarInteractionMode.FreeText, true)]
    [InlineData("team:1", CalendarInteractionMode.Regular, true)]
    [InlineData("team:1", CalendarInteractionMode.QuickEntry, true)]
    [InlineData("team:1", CalendarInteractionMode.FreeText, false)]
    [InlineData("shifts:1:1", (CalendarInteractionMode)3, false)]
    [InlineData("team:1", (CalendarInteractionMode)(-1), false)]
    [InlineData("not a key", CalendarInteractionMode.Regular, false)]
    public void IsModeAvailable_FollowsTheCalendarKind(string key, CalendarInteractionMode mode, bool expected)
    {
        CalendarModePreferenceService.IsModeAvailable(key, mode).Should().Be(expected);
    }

    // ---- wire names ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(CalendarInteractionMode.Regular, "regular")]
    [InlineData(CalendarInteractionMode.QuickEntry, "quickEntry")]
    [InlineData(CalendarInteractionMode.FreeText, "freeText")]
    public void TheWireNames_AreTheCamelCaseStringsOf05Section6(CalendarInteractionMode mode, string wire)
    {
        CalendarModePreferenceService.ToWireName(mode).Should().Be(wire);
        CalendarModePreferenceService.TryParseWireName(wire, out var parsed).Should().BeTrue();
        parsed.Should().Be(mode);

        // The same strings a camelCase JsonStringEnumConverter writes, so server-rendered page config and this
        // endpoint agree whichever way a page serializes the enum.
        JsonSerializer.Serialize(mode, CamelCaseEnums).Should().Be($"\"{wire}\"");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" regular")]
    [InlineData("Regular")]
    [InlineData("REGULAR")]
    [InlineData("QuickEntry")]
    [InlineData("quick_entry")]
    [InlineData("freetext")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("regular,freeText")]
    public void TheWireParse_IsExact_NoCaseFoldingNoNumbers(string? wire)
    {
        CalendarModePreferenceService.TryParseWireName(wire, out _).Should().BeFalse(wire);
    }

    [Fact]
    public void ToWireName_RefusesAnUndefinedMode()
    {
        var act = () => CalendarModePreferenceService.ToWireName((CalendarInteractionMode)9);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    // ---- fakes -----------------------------------------------------------------------------------------------------

    /// <summary>A clock the test advances by hand.</summary>
    private sealed class TickingTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Runs <paramref name="competingWrite"/> once, just before the first SaveChanges of a context.</summary>
    private sealed class BeforeFirstSaveInterceptor : SaveChangesInterceptor
    {
        private readonly Action _competingWrite;

        public BeforeFirstSaveInterceptor(Action competingWrite) => _competingWrite = competingWrite;

        public bool Fired { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Fired)
            {
                Fired = true;
                _competingWrite();
            }
            return ValueTask.FromResult(result);
        }
    }
}
