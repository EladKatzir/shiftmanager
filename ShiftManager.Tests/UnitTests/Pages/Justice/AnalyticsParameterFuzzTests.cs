using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ShiftManager.Services;
using ShiftManager.Tests.UnitTests.Services.Justice;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 sections 6.2 / 7.7: a hostile or malformed query string never produces an exception. Every case is run on the page and on the
/// fragment, on each tab, against the REAL service and builders over the G3 world, and must answer 200 (a page / a partial) or 403, with no error
/// message raised by the page (so no builder threw behind a catch), and the period arrows of the result must not throw at the edge of the dates.
/// </summary>
public sealed class AnalyticsParameterFuzzTests : IDisposable
{
    private readonly AnalyticsPageKit _kit = new();

    public AnalyticsParameterFuzzTests()
    {
        _kit.World.Golden3();
        _kit.World.Hierarchy(2, name: "Other M");
        _kit.World.Desk(50, "Other desk", 2);
        _kit.Allow([JusticeB3World.MoleculeId], [10, 20, 30]);
    }

    public void Dispose() => _kit.Dispose();

    [Theory]
    [InlineData("host=zzz")]
    [InlineData("tab=9")]
    [InlineData("period=7")]
    [InlineData("from=0001-01-01&period=week")]
    [InlineData("from=9999-12-31&period=month")]
    [InlineData("cmpFrom=9999-12-31&cmpTo=9999-12-31")]
    [InlineData("desk=-1")]
    [InlineData("cjt=-5")]
    [InlineData("mol=0")]
    [InlineData("fmol=-1")]
    public async Task AMalformedOrExtremeQuery_AnswersOkOrForbidden_NeverAnException(string query)
    {
        foreach (var tab in new[] { "shifts", "chores", "oncall" })
        {
            foreach (var handler in new[] { "page", "fragment" })
            {
                var model = _kit.RealModel(query.StartsWith("tab=", StringComparison.Ordinal) ? query : $"tab={tab}&{query}");

                var result = await AnalyticsPageKit.RunAsync(model, handler);

                result.Should().Match<IActionResult>(r => r is PageResult || r is PartialViewResult || r is ForbidResult, $"{tab} {handler} {query}");
                if (result is not ForbidResult)
                {
                    model.Error.Should().BeNull($"no builder may have thrown behind the page's catch ({tab} {handler} {query})");
                    var act = () => { _ = model.Tabs.Urls.Prev(); _ = model.Tabs.Urls.Next(); _ = model.Tabs.Urls.Self(); _ = model.Tabs.Urls.Csv(); };
                    act.Should().NotThrow($"the period arrows survive the edge of the dates ({tab} {handler} {query})");
                }
            }
        }
    }
}
