using System.Xml.Linq;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Localization;

/// <summary>
/// FX-6 fix round 1 (review FX-6 I-1, M-3, M-4): the wording of the release notes and of one toast, pinned against the code and
/// the labels the user interface really shows.
/// <list type="bullet">
/// <item>I-1: the "moderators may delete other people's notes" bullet must name the grants the Overview moderator rule really
/// checks (<c>CalendarAnnotationAuthorizer</c>, Overview case: system administrator, or AssignShifts / AssignChores / ManageOnDuty
/// on the desk) - in Hebrew and in English - and not <c>WriteOverviewNotes</c>, which is the near-universal note tier and the
/// desk Free Text writer, not a moderator grant.</item>
/// <item>M-3: the singular "מנחה" is not a term the user interface shows ("מנהלי הלוח").</item>
/// <item>M-4: in the partial-notification toast <c>{0}</c> is the number REACHED, so the label says so (not "the number of
/// recipients", which reads as the total).</item>
/// </list>
/// </summary>
public sealed class Fx6Round1WordingTests
{
    private static string Root => CssTestHelpers.LocateRepoRoot();

    private static Dictionary<string, string> Resx(string file) =>
        XDocument.Load(Path.Combine(Root, "Resources", file)).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "", StringComparer.Ordinal);

    private static readonly Dictionary<string, string> En = Resx("SharedResources.resx");
    private static readonly Dictionary<string, string> He = Resx("SharedResources.he-IL.resx");

    private static string Notes(string file) =>
        File.ReadAllText(Path.Combine(Root, "docs", "notes-excel", "release", file)).Replace("\r\n", "\n");

    private static string ModeratorBullet(string notes, string startsWith)
    {
        var line = notes.Split('\n').SingleOrDefault(l => l.StartsWith(startsWith, StringComparison.Ordinal));
        line.Should().NotBeNull($"the release notes have exactly one bullet starting with '{startsWith}'");
        return line!;
    }

    // ---- I-1 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheHebrewModeratorBullet_NamesTheRealOverviewGrants_AndNotTheNoteGrant()
    {
        var bullet = ModeratorBullet(Notes("RELEASE_NOTES.he.md"), "- מנהלי הלוח");

        bullet.Should().Contain("**למחוק**");
        bullet.Should().NotContain(He["Grant_WriteOverviewNotes"], "WriteOverviewNotes is the note tier of every user, not a moderator grant");
        foreach (var key in new[] { "Grant_AssignShifts", "Grant_AssignChores", "Grant_ManageOnDuty" })
            bullet.Should().Contain(He[key], $"the bullet names the grant '{He[key]}'");
        bullet.Should().Contain("מנהלי מערכת");
        bullet.Should().Contain("סקירה", "it says what applies to the Overview");
    }

    [Fact]
    public void TheEnglishModeratorBullet_SaysTheSameAsTheHebrewOne()
    {
        var bullet = ModeratorBullet(Notes("RELEASE_NOTES.en.md"), "- moderators");

        bullet.Should().Contain("**delete**");
        bullet.Should().NotContain("manage that desk's Overview", "no such grant exists");
        bullet.Should().NotContain(En["Grant_WriteOverviewNotes"], "WriteOverviewNotes is the note tier of every user, not a moderator grant");
        foreach (var key in new[] { "Grant_AssignShifts", "Grant_AssignChores", "Grant_ManageOnDuty" })
            bullet.Should().ContainEquivalentOf(En[key], $"the bullet names the grant '{En[key]}' as the user interface labels it");
        bullet.Should().Contain("Overview", "it says what applies to the Overview");
    }

    // ---- M-3 ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("מנחה")]
    [InlineData("מנחים")]
    [InlineData("מנחות")]
    public void TheHebrewReleaseNotes_NeverCallAModeratorByATermTheInterfaceDoesNotShow(string term)
    {
        Notes("RELEASE_NOTES.he.md").Should().NotContain(term, "the user interface says 'מנהלי הלוח'");
    }

    // ---- M-4 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePartialToast_SaysWhichNumberIsWhich_InBothLanguages()
    {
        // {0} = reached (calendar-annotation-notify.js: reached), {1} = missed. "Recipients: {0}" / "מספר הנמענים: {0}" read as the total.
        En["CalendarNotify_Partial"].Should().Contain("Notified: {0}").And.Contain("Not notified: {1}");
        En["CalendarNotify_Partial"].Should().NotContain("Recipients");
        He["CalendarNotify_Partial"].Should().Contain("שהודע להם: {0}", "the label of {0} says they WERE notified");
        He["CalendarNotify_Partial"].Should().Contain("שלא ניתן היה להודיע להם: {1}");
        He["CalendarNotify_Partial"].IndexOf("{0}", StringComparison.Ordinal).Should().BeLessThan(He["CalendarNotify_Partial"].IndexOf("{1}", StringComparison.Ordinal));
    }
}
