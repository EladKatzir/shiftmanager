using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Persistence;

/// <summary>
/// PT-07 (PD-4): the shape of <c>DeskHiddenShiftTypes</c> - one row per (desk, shift type), a deleted shift type or desk takes its
/// hide rows, the tenant query filter shows a desk its own rows only, and nothing references a user (the user-delete flow meets no new
/// reference). Real SQLite with foreign keys ON (the model, as <c>EnsureCreated</c> builds it; the migration has its own test).
/// </summary>
public sealed class DeskHiddenShiftTypeSchemaTests : IDisposable
{
    private readonly K _kit = K.Create();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task TheSameShiftType_OnTheSameDesk_CannotBeStoredTwice()
    {
        _kit.AddHidden(K.DeskA, K.StHome);

        Action act = () => _kit.AddHidden(K.DeskA, K.StHome);

        act.Should().Throw<DbUpdateException>("(CompanyId, ShiftTypeId) is unique");
        (await _kit.HiddenRowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task TheSameShiftType_OnTwoDesks_IsTwoRows()
    {
        _kit.AddHidden(K.DeskA, K.StHome);
        _kit.AddHidden(K.DeskB, K.StHome);

        (await _kit.HiddenRowsAsync()).Select(h => h.CompanyId).Should().BeEquivalentTo(new[] { K.DeskA, K.DeskB });
    }

    [Fact]
    public async Task DeletingTheShiftType_DeletesItsHideRows_OnEveryDesk()
    {
        _kit.AddHidden(K.DeskA, K.StCustomAlhut);
        _kit.AddHidden(K.DeskB, K.StCustomAlhut);
        _kit.AddHidden(K.DeskA, K.StHome);

        await _kit.Db.ShiftTypes.Where(s => s.Id == K.StCustomAlhut).ExecuteDeleteAsync();

        (await _kit.HiddenRowsAsync()).Should().ContainSingle().Which.ShiftTypeId.Should().Be(K.StHome);
    }

    [Fact]
    public async Task DeletingTheDesk_DeletesItsHideRows()
    {
        _kit.AddHidden(K.DeskM2, K.StHome);
        _kit.AddHidden(K.DeskA, K.StHome);

        await _kit.Db.Companies.Where(c => c.Id == K.DeskM2).ExecuteDeleteAsync();

        (await _kit.HiddenRowsAsync()).Should().ContainSingle().Which.CompanyId.Should().Be(K.DeskA);
    }

    [Fact]
    public async Task TheTableReferencesTheShiftTypeAndTheDesk_AndNothingElse()
    {
        // Two cascading keys. HiddenByUserId is a plain stamp: a key to AppUser would add one more reason for the user delete to fail.
        await using var command = _kit.Connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_key_list(\"DeskHiddenShiftTypes\")";
        var keys = new List<(string Table, string From, string OnDelete)>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                keys.Add((reader.GetString(reader.GetOrdinal("table")), reader.GetString(reader.GetOrdinal("from")),
                    reader.GetString(reader.GetOrdinal("on_delete"))));
        }

        keys.Should().BeEquivalentTo(new[]
        {
            ("ShiftTypes", "ShiftTypeId", "CASCADE"),
            ("Companies", "CompanyId", "CASCADE")
        });
    }

    [Fact]
    public async Task TheTenantFilter_ShowsADeskItsOwnRows_Only()
    {
        _kit.AddHidden(K.DeskA, K.StHome);
        _kit.AddHidden(K.DeskB, K.StHome);
        _kit.AddHidden(K.DeskB, K.StOffline);

        (await _kit.RequestDb(K.DeskA).DeskHiddenShiftTypes.Select(h => h.ShiftTypeId).ToListAsync())
            .Should().BeEquivalentTo(new[] { K.StHome });
        (await _kit.RequestDb(K.DeskB).DeskHiddenShiftTypes.Select(h => h.ShiftTypeId).ToListAsync())
            .Should().BeEquivalentTo(new[] { K.StHome, K.StOffline });
        (await _kit.RequestDb(K.DeskM2).DeskHiddenShiftTypes.CountAsync()).Should().Be(0);
        (await _kit.Db.DeskHiddenShiftTypes.IgnoreQueryFilters().CountAsync()).Should().Be(3);
    }
}
