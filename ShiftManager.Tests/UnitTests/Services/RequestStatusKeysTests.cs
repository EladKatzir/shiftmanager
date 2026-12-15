using FluentAssertions;
using ShiftManager.Models.Support;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-12b concern 2: the requests pages print a request's status through <c>Localizer[status.ToString()]</c>; the dual-approval
/// state <c>PendingSecondApproval</c> had no resx entry, so the raw key was shown. Every <see cref="RequestStatus"/> value has an
/// entry in both resx files.
/// </summary>
public sealed class RequestStatusKeysTests
{
    public static IEnumerable<object[]> Statuses() => Enum.GetValues<RequestStatus>().Select(s => new object[] { s.ToString() });

    [Theory]
    [MemberData(nameof(Statuses))]
    public void EveryRequestStatus_HasAnEnglishAndAHebrewText(string status)
    {
        ResxStringLocalizer.Raw(status, "en-US").Should().NotBeNullOrWhiteSpace();
        ResxStringLocalizer.Raw(status, "he-IL").Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void PendingSecondApproval_HasTheOwnersWording()
    {
        ResxStringLocalizer.Raw("PendingSecondApproval", "en-US").Should().Be("Pending second approval");
        ResxStringLocalizer.Raw("PendingSecondApproval", "he-IL").Should().Be("ממתין לאישור שני");
    }
}
