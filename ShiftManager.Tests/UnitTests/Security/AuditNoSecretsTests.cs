using System.Text.Json;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// PT-25a security pin: no password and no secret ever reaches an audit row. A typed password is a sentinel string that is searched for
/// in EVERY field of EVERY row the sign-in flow writes (successful, failed, locked-out, unknown account); the stored hash and salt are
/// searched for too; and the e-mail typed for an unknown account is not copied into its row.
/// </summary>
public sealed class AuditNoSecretsTests : IDisposable
{
    private readonly LoginAuditKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private static IEnumerable<string> Fields(RecordedAudit row)
        => new[] { row.Action, row.EntityType, row.Description, row.Details ?? string.Empty };

    [Fact]
    public async Task AFailedSignIn_NeverCarriesTheTypedPassword()
    {
        _kit.AddUser("dana@desk.test", "Dana Levi", failedAttempts: 9);

        await _kit.NewLogin("dana@desk.test", LoginAuditKit.SentinelPassword).OnPostAsync();     // wrong password, then the lockout
        await _kit.NewLogin("dana@desk.test", LoginAuditKit.SentinelPassword).OnPostAsync();     // refused: locked
        await _kit.NewLogin("ghost@nowhere.test", LoginAuditKit.SentinelPassword).OnPostAsync(); // unknown account

        _kit.Audit.Entries.Should().HaveCountGreaterThan(3, "every outcome wrote its row");
        foreach (var row in _kit.Audit.Entries)
            Fields(row).Should().OnlyContain(f => !f.Contains(LoginAuditKit.SentinelPassword, StringComparison.Ordinal),
                $"the {row.Action} row must not hold the typed password");
    }

    [Fact]
    public async Task ASuccessfulSignIn_NeverCarriesThePasswordOrTheStoredHash()
    {
        var id = _kit.AddUser("dana@desk.test", "Dana Levi", password: LoginAuditKit.SentinelPassword);
        var user = _kit.Db.Users.Single(u => u.Id == id);
        var hashBase64 = Convert.ToBase64String(user.PasswordHash);
        var saltBase64 = Convert.ToBase64String(user.PasswordSalt);
        var hashHex = Convert.ToHexString(user.PasswordHash);

        await _kit.NewLogin("dana@desk.test", LoginAuditKit.SentinelPassword).OnPostAsync();

        _kit.Audit.Entries.Should().ContainSingle();
        foreach (var field in Fields(_kit.Audit.Entries[0]))
        {
            field.Should().NotContain(LoginAuditKit.SentinelPassword);
            field.Should().NotContain(hashBase64).And.NotContain(saltBase64);
            field.ToUpperInvariant().Should().NotContain(hashHex.ToUpperInvariant());
        }
    }

    [Fact]
    public async Task AnUnknownAccount_DoesNotCopyTheTypedAddress_AndSerialisedRowsStayFreeOfIt()
    {
        _kit.AddUser("dana@desk.test", "Dana Levi");

        await _kit.NewLogin("ghost.typo@nowhere.test", "not-the-password").OnPostAsync();

        var row = _kit.Audit.Entries.Should().ContainSingle().Subject;
        JsonSerializer.Serialize(row).Should().NotContain("ghost").And.NotContain("nowhere");
    }
}
