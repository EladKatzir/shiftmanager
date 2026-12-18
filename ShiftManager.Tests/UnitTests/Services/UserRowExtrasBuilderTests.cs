using System.Globalization;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// The per-user data every By User calendar row shows next to the name: the hometype (the sub-label under the name) and the
/// qualification chip (first qualification, plus "+" when there are more; the tooltip carries the full list).
/// </summary>
public sealed class UserRowExtrasBuilderTests : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly CultureInfo _savedUi = CultureInfo.CurrentUICulture;

    public UserRowExtrasBuilderTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = _savedUi;
        _db.Dispose();
        _conn.Dispose();
    }

    private static AppUser User(int id, string? certifications = null, int? homeTypeId = null)
        => new() { Id = id, CompanyId = 1, DisplayName = $"U{id}", Certifications = certifications, HomeTypeId = homeTypeId };

    private HomeType AddHomeType(string name, string? nameHe = null, bool active = true, int moleculeId = 1)
    {
        var ht = new HomeType { CompanyId = 1, MoleculeId = moleculeId, Name = name, NameHe = nameHe, IsActive = active, CreatedBy = 1 };
        _db.HomeTypes.Add(ht);
        _db.SaveChanges();
        return ht;
    }

    // ------------------------------------------------------------ qualification parsing

    [Fact]
    public void Parse_JsonArray_ReturnsTrimmedDistinctInOrder()
    {
        var parsed = QualificationsParser.Parse("[\" Pilot \",\"Medic\",\"pilot\",\"\",\"  \",\"Medic\",\"Driver\"]");

        parsed.Should().Equal("Pilot", "Medic", "Driver");
    }

    [Fact]
    public void Parse_LegacyCommaString_Works()
    {
        QualificationsParser.Parse(" Pilot , Medic,, Driver ,pilot").Should().Equal("Pilot", "Medic", "Driver");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[]")]
    [InlineData("[\"\",\" \"]")]
    [InlineData(",,,")]
    public void Parse_NullEmptyOrBlank_ReturnsEmpty(string? stored)
    {
        QualificationsParser.Parse(stored).Should().BeEmpty();
    }

    [Theory]
    [InlineData("[\"unterminated")]
    [InlineData("[1,2")]
    [InlineData("[{\"a\":1}]")]
    public void Parse_BrokenOrNonStringJson_NeverThrows_AndNeverYieldsJunk(string stored)
    {
        var parsed = QualificationsParser.Parse(stored);

        parsed.Should().NotContain(s => s.Contains('[') || s.Contains('"') || s.Contains('{'), "raw JSON fragments must never reach a chip");
    }

    [Fact]
    public void Parse_LegacyHebrewAcronymWithQuote_IsKept()
    {
        // the double quote is the gershayim of an acronym (מ"כ, מפ"צ), not a JSON fragment
        QualificationsParser.Parse("מ\"כ, חובש, מפ\"צ").Should().Equal("מ\"כ", "חובש", "מפ\"צ");
    }

    [Fact]
    public void Parse_HebrewValues_AreKeptAsTyped()
    {
        QualificationsParser.Parse("[\"קורס מפקדים\",\"חובש\"]").Should().Equal("קורס מפקדים", "חובש");
    }

    // ------------------------------------------------------------ chip

    [Fact]
    public async Task Build_NoQualifications_NoChip()
    {
        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { User(1), User(2, "[]"), User(3, "garbage[") });

        map[1].Qualification.Should().BeNull();
        map[2].Qualification.Should().BeNull();
        map[3].Qualification.Should().BeNull("a value that parses to nothing shows no empty chip");
    }

    [Fact]
    public async Task Build_One_FirstOnly_NoPlus()
    {
        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { User(1, "[\"Pilot\"]") });

        var chip = map[1].Qualification!;
        chip.First.Should().Be("Pilot");
        chip.Extra.Should().Be(0);
        chip.Text.Should().Be("Pilot");
        chip.All.Should().Be("Pilot");
    }

    [Fact]
    public async Task Build_Three_FirstPlusAndFullList()
    {
        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { User(1, "[\"Pilot\",\"Medic\",\"Driver\"]") });

        var chip = map[1].Qualification!;
        chip.First.Should().Be("Pilot");
        chip.Extra.Should().Be(2);
        chip.Text.Should().Be("Pilot+");
        chip.All.Should().Be("Pilot, Medic, Driver");
    }

    [Fact]
    public async Task Build_DuplicatesCollapse_SoTwoCopiesOfOneQualificationShowNoPlus()
    {
        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { User(1, "Pilot, pilot ,PILOT") });

        map[1].Qualification!.Text.Should().Be("Pilot");
    }

    // ------------------------------------------------------------ hometype sub-label

    [Fact]
    public async Task Build_ActiveHomeType_LabelsTheUser()
    {
        var ht = AddHomeType("Rotation A");

        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { User(1, homeTypeId: ht.Id) }, moleculeId: 1);

        map[1].HomeTypeLabel.Should().Be("Rotation A");
    }

    [Fact]
    public async Task Build_InactiveDeletedOrMissingHomeType_NoLabel()
    {
        var inactive = AddHomeType("Off", active: false);

        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[]
        {
            User(1, homeTypeId: inactive.Id),
            User(2, homeTypeId: 9999),   // deleted
            User(3, homeTypeId: null)
        }, moleculeId: 1);

        map[1].HomeTypeLabel.Should().BeNull();
        map[2].HomeTypeLabel.Should().BeNull();
        map[3].HomeTypeLabel.Should().BeNull();
    }

    [Fact]
    public async Task Build_HomeTypeOfAnotherMolecule_NoLabel()
    {
        var foreign = AddHomeType("Foreign", moleculeId: 2);

        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { User(1, homeTypeId: foreign.Id) }, moleculeId: 1);

        map[1].HomeTypeLabel.Should().BeNull();
    }

    [Fact]
    public async Task Build_HebrewCulture_UsesNameHe_ElseName()
    {
        var both = AddHomeType("Night rotation", "סבב לילה");
        var englishOnly = AddHomeType("Plain");
        var users = new[] { User(1, homeTypeId: both.Id), User(2, homeTypeId: englishOnly.Id) };

        CultureInfo.CurrentUICulture = new CultureInfo("he-IL");
        var hebrew = await UserRowExtrasBuilder.BuildAsync(_db, users, moleculeId: 1);
        CultureInfo.CurrentUICulture = new CultureInfo("en-US");
        var english = await UserRowExtrasBuilder.BuildAsync(_db, users, moleculeId: 1);

        hebrew[1].HomeTypeLabel.Should().Be("סבב לילה");
        hebrew[2].HomeTypeLabel.Should().Be("Plain", "a hometype with no Hebrew name falls back to its name");
        english[1].HomeTypeLabel.Should().Be("Night rotation");
    }

    [Fact]
    public async Task Build_NoMoleculeGiven_StillLabelsActiveHomeTypes()
    {
        var ht = AddHomeType("Rotation A", moleculeId: 7);

        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { User(1, homeTypeId: ht.Id) });

        map[1].HomeTypeLabel.Should().Be("Rotation A");
    }

    [Fact]
    public async Task Build_NoMoleculeGiven_AUserWhoseDeskSitsInAnotherMoleculeThanTheRotation_GetsNoLabel()
    {
        // Overview / Team pass no molecule. A user whose primary desk moved to another molecule keeps their old HomeTypeId; the sync
        // gives them no rows from it, so the calendar must not label them with it either.
        _db.Companies.AddRange(
            new Company { Id = 1, MoleculeId = 1, Name = "C1", DisplayName = "C1" },
            new Company { Id = 2, MoleculeId = 2, Name = "C2", DisplayName = "C2" });
        _db.SaveChanges();
        var ht = AddHomeType("Rotation A", moleculeId: 1);
        var stayed = User(1, homeTypeId: ht.Id);                                  // desk 1 = molecule 1: the rotation's own
        var moved = User(2, homeTypeId: ht.Id); moved.CompanyId = 2;              // desk 2 = molecule 2

        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { stayed, moved });

        map[1].HomeTypeLabel.Should().Be("Rotation A");
        map[2].HomeTypeLabel.Should().BeNull();
    }

    [Fact]
    public async Task Build_EveryUserGetsAnEntry_EvenWithNothingToShow()
    {
        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { User(1), User(2) });

        map.Keys.Should().BeEquivalentTo(new[] { 1, 2 });
        map[1].Should().Be(UserRowExtras.None);
        UserRowExtrasBuilder.For(map, 99).Should().Be(UserRowExtras.None, "an unknown user id never throws");
    }

    [Fact]
    public async Task Build_AUserListedTwice_IsNotAnError()
    {
        var map = await UserRowExtrasBuilder.BuildAsync(_db, new[] { User(1, "[\"Pilot\"]"), User(1, "[\"Pilot\"]") });

        map.Should().ContainKey(1);
    }
}
