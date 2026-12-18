using FluentAssertions;
using Microsoft.Extensions.Localization;
using Moq;
using ShiftManager.Services;
using ShiftManager.Services.Audit;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-26 (B3): the words of an audit row. <see cref="AuditLabels"/> replaced eight inline lookups (four on the Audit Log page, four on the owner's Audit
/// Search page) and added the automatic rows: <c>Auto:{Entity}:{Operation}</c> reads "Automatic: Shift Type changed", the cap row <c>Auto:Bulk</c> says
/// "many changes in one save", every hand-written action keeps its own label, and what has no label shows its raw name (never an empty cell, never a
/// resource key). The real resource files stand behind the localizer, in each language.
/// </summary>
public sealed class AuditLabelsTests
{
    private static readonly IStringLocalizer Localizer = new ResxStringLocalizer();

    [Fact]
    public void AnAutomaticAction_InEnglish_NamesTheEntityAndWhatHappenedToIt()
    {
        using var _ = UiCulture.Set("en-US");

        AuditLabels.ActionLabel(Localizer, "Auto:ShiftType:Modified").Should().Be("Automatic: Shift Type changed");
        AuditLabels.ActionLabel(Localizer, "Auto:ShiftAssignment:Added").Should().Be("Automatic: Shift Assignment added");
        AuditLabels.ActionLabel(Localizer, "Auto:Chore:Deleted").Should().Be("Automatic: Chore removed");
    }

    [Fact]
    public void AnAutomaticAction_InHebrew_IsHebrewAndNamesTheEntity()
    {
        using var _ = UiCulture.Set("he-IL");

        AuditLabels.ActionLabel(Localizer, "Auto:ShiftType:Modified").Should().Be("אוטומטי: סוג משמרת – שינוי");
        AuditLabels.ActionLabel(Localizer, "Auto:Chore:Deleted").Should().Be("אוטומטי: מטלה – הסרה");   // nouns, not "נוסף/הוסר": one sentence must fit a feminine entity as well as a masculine one
        AuditLabels.ActionLabel(Localizer, "Auto:ShiftAssignment:Added").Should().Be("אוטומטי: שיבוץ משמרת – הוספה");
    }

    [Fact]
    public void AnAutomaticAction_OfAnEntityWithoutALabel_ShowsTheRawEntityName_AndAnEntityWithoutALabelIsItsRawName()
    {
        using var _ = UiCulture.Set("en-US");

        AuditLabels.ActionLabel(Localizer, "Auto:Zebra:Added").Should().Be("Automatic: Zebra added");
        AuditLabels.EntityLabel(Localizer, "Zebra").Should().Be("Zebra");
    }

    [Fact]
    public void AHandWrittenAction_KeepsItsOwnLabel_AndAnUnknownOneIsItsRawName()
    {
        using (UiCulture.Set("en-US"))
        {
            AuditLabels.ActionLabel(Localizer, "TimeOffRequestApproved").Should().Be("Time Off Request Approved");
            AuditLabels.ActionLabel(Localizer, "NoSuchActionYet").Should().Be("NoSuchActionYet");
        }

        using (UiCulture.Set("he-IL"))
            AuditLabels.ActionLabel(Localizer, "TimeOffRequestApproved").Should().Be("בקשת חופשה אושרה");
    }

    [Fact]
    public void TheCapRow_SaysManyChangesInOneSave_InBothLanguages()
    {
        using (UiCulture.Set("en-US"))
            AuditLabels.ActionLabel(Localizer, "Auto:Bulk").Should().Be("Automatic: many changes in one save");
        using (UiCulture.Set("he-IL"))
            AuditLabels.ActionLabel(Localizer, "Auto:Bulk").Should().Be("אוטומטי: שינויים רבים בשמירה אחת");
    }

    [Theory]
    [InlineData("Company", "company", "Company", "דסק")]
    [InlineData("Molecule", "molecule", "Molecule", "זרוע")]
    [InlineData("Area", "area", "Area", "אזור")]
    [InlineData("Department", "department", "Department", "מחלקה")]
    [InlineData("Project", "project", "Project", "פרויקט")]
    public void TheEntityTypeSpelling_DoesNotChangeTheLabel(string handWritten, string capture, string english, string hebrew)
    {
        // B2 writes the catalog names company / molecule / area (lower case); ten hand-written sites write Company / Molecule / Area. One label.
        using (UiCulture.Set("en-US"))
        {
            AuditLabels.EntityLabel(Localizer, handWritten).Should().Be(english);
            AuditLabels.EntityLabel(Localizer, capture).Should().Be(english);
        }

        using (UiCulture.Set("he-IL"))
        {
            AuditLabels.EntityLabel(Localizer, handWritten).Should().Be(hebrew);
            AuditLabels.EntityLabel(Localizer, capture).Should().Be(hebrew);
        }
    }

    [Fact]
    public void AnAutomaticAction_OfALowerCaseCatalogName_ReadsLikeTheHandWrittenSpelling()
    {
        using var _ = UiCulture.Set("en-US");

        AuditLabels.ActionLabel(Localizer, "Auto:company:Modified").Should().Be("Automatic: Company changed");
        AuditLabels.ActionLabel(Localizer, "Auto:molecule:Added").Should().Be("Automatic: Molecule added");
    }

    [Fact]
    public void AMalformedAutomaticAction_IsItsRawText_AndNothingThrows()
    {
        using var _ = UiCulture.Set("en-US");

        foreach (var action in new[] { "Auto:", "Auto:X", "Auto:X:", "Auto::Added", "Auto" })
            AuditLabels.ActionLabel(Localizer, action).Should().NotBeNullOrEmpty();

        AuditLabels.ActionLabel(Localizer, "Auto:").Should().Be("Auto:");
        AuditLabels.ActionLabel(Localizer, null).Should().BeEmpty();
        AuditLabels.ActionLabel(Localizer, "").Should().BeEmpty();
        AuditLabels.EntityLabel(Localizer, null).Should().BeEmpty();
        AuditLabels.EntityLabel(Localizer, "").Should().BeEmpty();
    }

    [Fact]
    public void ALocalizerThatAnswersNothing_FallsBackToTheRawNames()
    {
        // A loose mock answers null for the indexer: the label code must treat that as "no label", not throw.
        var silent = new Mock<IStringLocalizer>();

        AuditLabels.ActionLabel(silent.Object, "Auto:ShiftType:Modified").Should().Be("Auto:ShiftType:Modified");
        AuditLabels.ActionLabel(silent.Object, "TimeOffRequestApproved").Should().Be("TimeOffRequestApproved");
        AuditLabels.EntityLabel(silent.Object, "ShiftType").Should().Be("ShiftType");
    }

    [Fact]
    public void AnOperationOfTheCapture_HasAWordInEachLanguage_AndAnUnknownOneIsItsRawName()
    {
        using (UiCulture.Set("en-US"))
        {
            AuditLabels.OperationLabel(Localizer, "Added").Should().Be("added");
            AuditLabels.OperationLabel(Localizer, "Modified").Should().Be("changed");
            AuditLabels.OperationLabel(Localizer, "Deleted").Should().Be("removed");
            AuditLabels.OperationLabel(Localizer, "Frobbed").Should().Be("Frobbed");
            AuditLabels.OperationLabel(Localizer, null).Should().BeEmpty();
        }

        using (UiCulture.Set("he-IL"))
        {
            AuditLabels.OperationLabel(Localizer, "Added").Should().Be("הוספה");
            AuditLabels.OperationLabel(Localizer, "Deleted").Should().Be("הסרה");
        }
    }

    [Fact]
    public void EveryTypeOfTheCaptureCatalog_HasAnEnglishAndAHebrewLabel()
    {
        // The audit pages show AuditEntity_{EntityType}: a catalog type without a label would show its class name to an owner reading Hebrew.
        AuditCaptureCatalog.Rules.Should().HaveCount(45);
        foreach (var rule in AuditCaptureCatalog.Rules)
        {
            var key = "AuditEntity_" + rule.CatalogName;
            var english = ResxStringLocalizer.Raw(key, "en-US");
            var hebrew = ResxStringLocalizer.Raw(key, "he-IL");

            english.Should().NotBeNullOrWhiteSpace($"{key} needs an English label");
            hebrew.Should().NotBeNullOrWhiteSpace($"{key} needs a Hebrew label");
            hebrew.Should().NotBe(english, $"{key}: the Hebrew label is translated, not a copy");
            hebrew.Should().MatchRegex("[\u0590-\u05FF]", $"{key}: the Hebrew label is written in Hebrew letters");
        }
    }
}
