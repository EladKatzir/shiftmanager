using System.Runtime.CompilerServices;
using FluentAssertions;
using ShiftManager.Data.SeedData;
using ShiftManager.Models;
using ShiftManager.Models.Support;

namespace ShiftManager.Tests.UnitTests.Security;

/// <summary>
/// Pins EVERY shipped (template, grant, scope, flags) row. Per-template COUNT tests cannot see a scope change, so a seed
/// edit could silently widen or narrow a role. A deliberate change shows up here as a short, readable diff and the
/// snapshot file is updated in the same commit (UPDATE_SEED_SNAPSHOT=1 rewrites it).
///
/// Also pins the one change made for the Lead: ManageJoinRequests (116) is molecule-wide and not limited to the Lead's
/// own job type - the single grant that decides which users /Admin/Users lists for a Lead.
/// </summary>
public class RoleTemplateSeedSnapshotTests
{
    private static string SnapshotPath([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "RoleTemplateSeedSnapshot.txt");

    private static List<string> Current() =>
        RoleTemplateSeed.GetRoleTemplateGrants()
            .OrderBy(g => g.RoleTemplateId).ThenBy(g => g.GrantTypeId).ThenBy(g => g.TargetJobTypeId)
            .Select(g => $"T{g.RoleTemplateId} G{g.GrantTypeId} jt={(g.TargetJobTypeId?.ToString() ?? "-")} {g.ScopeMode} ownJobType={(g.UseOwnJobType ? 1 : 0)} canOwn={(g.CanOwn ? 1 : 0)} canGive={(g.CanGive ? 1 : 0)}")
            .ToList();

    [Fact]
    public void EveryShippedGrantRow_MatchesTheSnapshot()
    {
        var path = SnapshotPath();
        var current = Current();

        if (Environment.GetEnvironmentVariable("UPDATE_SEED_SNAPSHOT") == "1")
        {
            File.WriteAllLines(path, current);
            return;
        }

        File.Exists(path).Should().BeTrue($"the snapshot {path} is missing - run once with UPDATE_SEED_SNAPSHOT=1");
        var expected = File.ReadAllLines(path).Where(l => l.Length > 0).ToList();

        var added = current.Except(expected).ToList();
        var removed = expected.Except(current).ToList();
        (added.Count + removed.Count).Should().Be(0,
            "a seed change must be deliberate. Now in the seed but not in the snapshot:\n  " + string.Join("\n  ", added) +
            "\nIn the snapshot but no longer in the seed:\n  " + string.Join("\n  ", removed) +
            "\nIf intended, rerun with UPDATE_SEED_SNAPSHOT=1 and commit the snapshot with the change.");
    }

    [Fact]
    public void Lead_ManageJoinRequests_IsMoleculeWide_AndNotLimitedToOwnJobType()
    {
        var row = RoleTemplateSeed.GetRoleTemplateGrants().Single(g => g.RoleTemplateId == 3 && g.GrantTypeId == 116);

        row.ScopeMode.Should().Be(GrantScopeMode.ExpandToMolecule);
        row.UseOwnJobType.Should().BeFalse("a (molecule + job type) row also matches null-job-type requests in every desk");
        row.TargetJobTypeId.Should().BeNull();
        row.CanOwn.Should().BeTrue();
        row.CanGive.Should().BeFalse("a Lead may use the grant, not pass it on");
    }

    [Fact]
    public void Lead_KeepsWhatTheMoleculeWideListNeedsToAct_ButNotDirectorPower()
    {
        // 116 decides who is LISTED; every write on the page is gated by 118 (already molecule-wide) and bounded by the rank guard.
        var rows = RoleTemplateSeed.GetRoleTemplateGrants().Where(g => g.RoleTemplateId == 3).ToList();
        rows.Single(g => g.GrantTypeId == 118).ScopeMode.Should().Be(GrantScopeMode.ExpandToMolecule);
        rows.Single(g => g.GrantTypeId == 114).ScopeMode.Should().Be(GrantScopeMode.SameAsRole); // ManagerHomeAccess page gate
        rows.Should().NotContain(g => g.GrantTypeId == 113, "DirectorHubAccess would let a Lead hand out Manager/Director roles");
        rows.Should().NotContain(g => g.GrantTypeId == 57, "AdminAccess is the Owner's universal exemption");
    }
}
