using ShiftManager.Models;

namespace ShiftManager.Services;

/// <summary>
/// The URL tokens of the Justice page (plan 4.1 / 5.1): <c>period=week|2weeks|month|custom</c>, <c>cmp=prev|month|custom</c>,
/// <c>basis=bysize|equalshare</c>, <c>rows=people|desks</c>, <c>tab=shifts|chores|oncall</c>. Parsing is case-insensitive
/// and an explicit map: it never goes through <c>Enum.Parse</c>, so a number ("1") or an enum name that is not a token
/// ("TwoWeeks", "Previous") cannot sneak in. An unknown or empty value is "absent" (null) for the period and the
/// comparison, which have their own defaults in <see cref="FairnessPeriods"/>, and the default of its family for the rest.
/// The old <c>basis=BySize|EqualShare</c> links parse too.
/// </summary>
public static class FairnessTokens
{
    public static FairnessPeriodKind? ParsePeriod(string? value) => Normalize(value) switch
    {
        "week" => FairnessPeriodKind.Week,
        "2weeks" => FairnessPeriodKind.TwoWeeks,
        "month" => FairnessPeriodKind.Month,
        "custom" => FairnessPeriodKind.Custom,
        _ => null,
    };

    public static FairnessCompareKind? ParseCompare(string? value) => Normalize(value) switch
    {
        "prev" => FairnessCompareKind.Previous,
        "month" => FairnessCompareKind.MonthEarlier,
        "custom" => FairnessCompareKind.Custom,
        _ => null,
    };

    public static FairnessBasis ParseBasis(string? value) => Normalize(value) switch
    {
        "equalshare" => FairnessBasis.EqualShare,
        _ => FairnessBasis.BySize,
    };

    public static FairnessRowsMode ParseRows(string? value) => Normalize(value) switch
    {
        "desks" => FairnessRowsMode.Desks,
        _ => FairnessRowsMode.People,
    };

    public static FairnessTab ParseTab(string? value) => Normalize(value) switch
    {
        "chores" => FairnessTab.Chores,
        "oncall" => FairnessTab.OnCall,
        _ => FairnessTab.Shifts,
    };

    public static string Token(FairnessPeriodKind kind) => kind switch
    {
        FairnessPeriodKind.Week => "week",
        FairnessPeriodKind.TwoWeeks => "2weeks",
        FairnessPeriodKind.Custom => "custom",
        _ => "month",
    };

    public static string Token(FairnessCompareKind kind) => kind switch
    {
        FairnessCompareKind.MonthEarlier => "month",
        FairnessCompareKind.Custom => "custom",
        _ => "prev",
    };

    public static string Token(FairnessBasis basis) => basis == FairnessBasis.EqualShare ? "equalshare" : "bysize";

    public static string Token(FairnessRowsMode rows) => rows == FairnessRowsMode.Desks ? "desks" : "people";

    public static string Token(FairnessTab tab) => tab switch
    {
        FairnessTab.Chores => "chores",
        FairnessTab.OnCall => "oncall",
        _ => "shifts",
    };

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();
}
