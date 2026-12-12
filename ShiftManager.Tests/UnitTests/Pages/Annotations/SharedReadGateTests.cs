using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// UI-02 fix round 1, review I-6. <c>GET Cell</c> and <c>GET CellFragment</c> each carried a verbatim copy of the draft
/// gate (owner-only 404 / 409 <c>DRAFT_INACTIVE</c> / 400), of the write facts (the validator's roster and subject on a
/// writable level) and of the staged-value filter. The gate is security-relevant: a later fix to one copy (a session-scope
/// check, say) would silently miss the other. They now live ONCE in <see cref="AnnotationEndpointModel"/>.
/// <para>Behaviour is unchanged and pinned by <c>CellFragmentEndpointTests</c> and the <c>GET Cell</c> tests; these guards
/// only make sure the duplicates do not come back.</para>
/// </summary>
public class SharedReadGateTests
{
    private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static string Source(string file) =>
        CssTestHelpers.ReadRepoFile("Pages", "Api", "Calendar", "Annotations", file);

    [Theory]
    [InlineData("CheckDraftSessionAsync")]
    [InlineData("WriteFactsAsync")]
    [InlineData("StagedForCellAsync")]
    public void TheSharedBase_OwnsTheGateAndTheFacts(string method)
    {
        typeof(AnnotationEndpointModel).GetMethod(method, Instance).Should().NotBeNull(
            "{0} must live in the shared endpoint base, once", method);
    }

    [Theory]
    [InlineData("Cell.cshtml.cs")]
    [InlineData("CellFragment.cshtml.cs")]
    public void TheTwoReadEndpoints_CallTheSharedHelpers_AndHoldNoCopyOfTheirLogic(string file)
    {
        var source = Regex.Replace(Source(file), @"/\*.*?\*/|//[^\r\n]*", "", RegexOptions.Singleline);

        source.Should().Contain("CheckDraftSessionAsync(").And.Contain("WriteFactsAsync(").And.Contain("StagedForCellAsync(");
        source.Should().NotContain("CheckSessionAsync(", "the session check is the base's, not copied into each endpoint");
        source.Should().NotContain("Validator.ValidateAsync(", "the write facts are the base's");
        source.Should().NotContain("DraftSessionAccess.", "the 404 / 409 mapping is the base's");
        source.Should().NotContain("GetStagedAsync(", "the staged filter is the base's");
    }

    [Fact]
    public void TheBase_HasEachCopyOfTheLogicExactlyOnce()
    {
        var source = Regex.Replace(Source("AnnotationEndpoint.cs"), @"/\*.*?\*/|//[^\r\n]*", "", RegexOptions.Singleline);

        Regex.Matches(source, Regex.Escape("CheckSessionAsync(")).Count.Should().Be(1);
        Regex.Matches(source, Regex.Escape("Validator.ValidateAsync(")).Count.Should().Be(1);
        Regex.Matches(source, Regex.Escape("GetStagedAsync(")).Count.Should().Be(1);
        Regex.Matches(source, Regex.Escape("DraftInactiveError")).Count.Should().Be(1);
    }
}
