using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// EVT-03: the REAL <see cref="OverviewCalendarBuilder"/> over a caller-supplied context, with the collaborators the
/// time-off and chores loads never touch (notes, localization) reduced to explicit no-op mocks (as in
/// <c>OverviewCalendarBuilderTests</c>), and the calendar annotations switch set to the value a test needs.
/// </summary>
public static class OverviewBuilderFactory
{
    /// <summary>The builder with <see cref="IAnnotationFeature.IsEnabledAsync"/> answering <paramref name="switchOn"/>.</summary>
    public static OverviewCalendarBuilder Create(AppDbContext db, bool switchOn)
    {
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        return Create(db, feature.Object);
    }

    /// <summary>The builder over a feature double the test controls (to count reads, for example).</summary>
    public static OverviewCalendarBuilder Create(AppDbContext db, IAnnotationFeature feature)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(feature);

        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));

        var companyLocalization = new Mock<ICompanyLocalizationService>();
        companyLocalization
            .Setup(s => s.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string __) => st.Key);

        var textEntryService = new Mock<ICalendarTextEntryService>();
        textEntryService
            .Setup(s => s.GetOverviewNotesForCompanyAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), string>());
        textEntryService
            .Setup(s => s.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>());

        return new OverviewCalendarBuilder(db, textEntryService.Object, companyLocalization.Object, localizer.Object, feature);
    }
}
