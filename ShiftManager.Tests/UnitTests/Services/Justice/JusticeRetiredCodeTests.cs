using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// Plan 10, B6 (4.10): the code the redesign replaced is gone, not just unused. A source scan of <c>Services/</c>, <c>Pages/</c>,
/// <c>Models/</c> and <c>wwwroot/js/</c> finds none of the retired names. The names are the members of the old
/// <c>IJusticeService</c> that <c>GetFairnessViewAsync</c> / <c>GetWhereToFocusAsync</c> replaced, the private helpers that only
/// served them, the old view-model records, and the old stylesheet. The resx keys that only that code read are gone too (plan 5.6 "resx cleanup"):
/// each is absent from both <c>SharedResources.resx</c> files, so a later change cannot quietly bring one back.
/// </summary>
public sealed class JusticeRetiredCodeTests
{
    /// <summary>The retired names (plan 4.10 and 5.1 "Deleted (B6)"). Matched as whole words; the stylesheet name as a literal.</summary>
    private static readonly string[] RetiredNames =
    {
        "GetJusticeViewAsync", "GetComparisonViewAsync", "GetSparklineSeriesAsync", "GetTargetsAsync", "GetInContextViewAsync",
        "ComputeSharesAndBothBases", "SumShiftCapacityPerCompanyAsync", "ResolveExpectedForCompanyOrMolecule",
        "JusticeQuery", "JusticeRow", "InContextJusticeViewModel", "justice.css",
    };

    /// <summary>
    /// The <c>Justice_*</c> keys whose last reader was deleted (the old page, panel and scripts), proven one by one by a whole-word search of the
    /// source, the scripts, the tests and the helpers. <c>Justice_Subtitle</c> and <c>Justice_LockBadge_Title</c> are NOT here: they are the
    /// updated values the plan pins in <c>ResxJusticeKeysTests</c>.
    /// </summary>
    private static readonly string[] RetiredResxKeys =
    {
        "Justice_AB_Active", "Justice_AB_ActiveAria", "Justice_AB_ClearTitle", "Justice_AB_Close", "Justice_AB_Compare", "Justice_AB_DeltaHint",
        "Justice_AB_From", "Justice_AB_Label", "Justice_AB_To", "Justice_AB_Vs", "Justice_BandKey_Aria", "Justice_BandLegend_Aria",
        "Justice_Band_Balanced", "Justice_Band_Over", "Justice_Band_SoftOver", "Justice_Band_SoftUnder", "Justice_Band_Under",
        "Justice_BasisTag_BySize_Title", "Justice_BasisTag_Equal_Title", "Justice_CappedRole_Aria", "Justice_CappedRole_Banner",
        "Justice_Caption_Donut", "Justice_Caption_Gauge", "Justice_Close", "Justice_Col_Actual", "Justice_Col_Bar", "Justice_Col_Deviation",
        "Justice_Col_Expected", "Justice_Col_ExpectedPct", "Justice_Col_Name", "Justice_Col_PctTotal", "Justice_Col_Trend", "Justice_Col_VsOther",
        "Justice_DevPill_Aria", "Justice_Done", "Justice_DonutAria", "Justice_DonutEyebrow", "Justice_DonutLegend_Aria", "Justice_DonutTotal",
        "Justice_DrillArrow_Label", "Justice_DrillArrow_Title", "Justice_DrillInto", "Justice_DrillInto_Aria", "Justice_DrillInto_Placeholder",
        "Justice_DrillMenu_AllUsersInMolecule", "Justice_DrillMenu_Companies", "Justice_DrillMenu_Molecules", "Justice_DrillMenu_Units",
        "Justice_Eligibility_VacationOverlap", "Justice_Empty_PickScope", "Justice_Empty_PickScope_Hint", "Justice_EquityRibbon_Aria",
        "Justice_ExcludeExempt", "Justice_Eyebrow", "Justice_Filter_AllCategories", "Justice_Filter_AllChoreCategories", "Justice_Filter_Category",
        "Justice_Filter_ChoreCategory", "Justice_GaugeAria", "Justice_GaugeEyebrow", "Justice_Help_SpreadIndex", "Justice_Level",
        "Justice_Level_CompaniesInMolecule", "Justice_Level_MoleculesInArea", "Justice_Level_UsersInCompany", "Justice_LockBadge",
        "Justice_MostOver", "Justice_MostOver_Aria", "Justice_MostUnder", "Justice_MostUnder_Aria", "Justice_NoTarget", "Justice_None",
        "Justice_NothingToBalance", "Justice_Panel_Actual", "Justice_Panel_Better", "Justice_Panel_OpenOnCalendar", "Justice_Panel_Spread",
        "Justice_Panel_Unchanged", "Justice_Panel_Worse", "Justice_PeriodEnd", "Justice_PeriodPresets_Aria", "Justice_PeriodStart",
        "Justice_Pick_Company", "Justice_Pick_None", "Justice_Planned", "Justice_Preset_Last3M", "Justice_Preset_LastMonth",
        "Justice_Preset_ThisMonth", "Justice_ReminderCard_Body", "Justice_ReminderCard_PathA_Action", "Justice_ReminderCard_PathA_Hint",
        "Justice_ReminderCard_PathA_Label", "Justice_ReminderCard_PathB_Action", "Justice_ReminderCard_PathB_Aria",
        "Justice_ReminderCard_PathB_Hint", "Justice_ReminderCard_PathB_Label", "Justice_ReminderCard_Title", "Justice_Ribbon_Label", "Justice_Rows",
        "Justice_SeverityAria", "Justice_SeverityDot_Title", "Justice_SpreadIndex", "Justice_Spread_Excellent", "Justice_Spread_Good",
        "Justice_Spread_Moderate", "Justice_Spread_Severe", "Justice_Spread_Uneven", "Justice_Table_Aria", "Justice_Table_Heading",
        "Justice_TargetUnitNote", "Justice_Targets", "Justice_Targets_ComingPhase2", "Justice_Trend_Aria", "Justice_Verdict_Heading",
        "Justice_WorkType", "Justice_WorkType_All", "Justice_WorkType_Chore", "Justice_WorkType_OnDuty", "Justice_WorkType_Shift",
    };

    private static readonly string[] ScannedRoots = { "Services", "Pages", "Models", Path.Combine("wwwroot", "js") };

    private static readonly string[] ScannedExtensions = { ".cs", ".cshtml", ".js" };

    [Fact]
    public void TheRetiredJusticeCode_AndItsResxKeys_AreGone()
    {
        var root = CssTestHelpers.LocateRepoRoot();
        var patterns = RetiredNames.ToDictionary(
            n => n,
            n => new Regex(n.Contains('.') ? Regex.Escape(n) : @"\b" + n + @"\b", RegexOptions.CultureInvariant));

        var findings = new List<string>();
        foreach (var scanned in ScannedRoots)
        {
            var folder = Path.Combine(root, scanned);
            Directory.Exists(folder).Should().BeTrue("the scanned folder " + scanned + " must exist");

            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                if (!ScannedExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/obj/") || relative.Contains("/bin/")) continue;

                var text = File.ReadAllText(file);
                foreach (var (name, pattern) in patterns)
                    if (pattern.IsMatch(text))
                        findings.Add(relative + ": " + name);
            }
        }

        // The old stylesheet is a file, not a name in a source file: it must be gone from disk too (nothing links it any more).
        if (File.Exists(Path.Combine(root, "wwwroot", "css", "justice.css")))
            findings.Add("wwwroot/css/justice.css: the file still exists");

        // The keys only that code read: absent from BOTH resx files (the parity tests need the same set in each).
        foreach (var resx in new[] { "SharedResources.resx", "SharedResources.he-IL.resx" })
        {
            var text = File.ReadAllText(Path.Combine(root, "Resources", resx));
            foreach (var key in RetiredResxKeys)
                if (text.Contains("<data name=\"" + key + "\"", StringComparison.Ordinal))
                    findings.Add("Resources/" + resx + ": key " + key);
        }

        // One string, so a failure lists every file and name at once (a collection assertion prints only the first item).
        string.Join("; ", findings).Should().BeEmpty("the retired Justice members, helpers, records, stylesheet and resx keys are deleted (plan 10, 4.10 and 5.6)");
    }
}
