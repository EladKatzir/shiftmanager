using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Owner;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.BlueprintsPageKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Browser finding F-3 (Blueprints "Edit name"): the dialog opened with the resource KEY in both fields, because the page asked the
/// client localization API for the key (it ignores the culture argument and falls back to the key when the key has no resx entry).
/// Now the page computes the CURRENT name of the type in BOTH languages (the resolver the title uses, asked in each language) and the
/// row carries them; and saving never turns a key-based name into a stored copy of its translation: a language whose text the user did
/// not change is left alone (the NameEn / NameHe column, the company override and the key stay as they were), and a save that changes
/// nothing writes nothing - no column, no override, no cache invalidation, no audit row.
/// </summary>
public sealed class BlueprintsEditNameTests : IDisposable
{
    private const int KeyBased = 40, CompanyKeyBased = 41, RealResxType = 42, CustomType = 44;

    private readonly K _kit = K.Create();
    public void Dispose() => _kit.Dispose();

    private static JsonElement Body(IActionResult result)
    {
        var json = result.Should().BeOfType<JsonResult>().Subject;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(json.Value));
        return doc.RootElement.Clone();
    }

    /// <summary>A key-based type (NameKey set, the bilingual columns empty = the name lives in the key) of Molecule 1 / Alhut.</summary>
    private void AddKeyBased(int id, ShiftScope scope = ShiftScope.Molecule, string? key = null, string? nameKey = null)
    {
        _kit.Db.ShiftTypes.Add(new ShiftType
        {
            Id = id,
            Key = key ?? $"PT_F3_{id}",
            Scope = scope,
            CompanyId = scope == ShiftScope.Company ? K.DeskA : null,
            MoleculeId = K.Molecule1,
            JobTypeId = K.Alhut,
            NameKey = nameKey ?? $"ShiftType_PT_F3_{id}_Name",
            NameEn = null,
            NameHe = null,
            Start = new TimeOnly(8, 0),
            End = new TimeOnly(16, 0)
        });
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
    }

    /// <summary>A custom type: a name key WITHOUT a resx entry; the names live in the columns (a custom key is never in the resx).</summary>
    private void AddCustom(int id, string nameEn, string? nameHe)
    {
        _kit.Db.ShiftTypes.Add(new ShiftType
        {
            Id = id, Key = "CUSTOM_PT_F3_" + id, Scope = ShiftScope.Molecule, MoleculeId = K.Molecule1, JobTypeId = K.Alhut,
            NameKey = "ShiftType_CUSTOM_PT_F3_" + id + "_Name", NameEn = nameEn, NameHe = nameHe,
            Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0)
        });
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();
    }

    /// <summary>What the page's name resolver answers for <paramref name="id"/> in each language (the kit's default mock reads the columns).</summary>
    private void Resolves(int id, string en, string he)
    {
        _kit.Localization.Setup(l => l.ResolveShiftTypeNameAsync(It.Is<ShiftType>(s => s.Id == id), It.IsAny<int>(), "en-US")).ReturnsAsync(en);
        _kit.Localization.Setup(l => l.ResolveShiftTypeNameAsync(It.Is<ShiftType>(s => s.Id == id), It.IsAny<int>(), "he-IL")).ReturnsAsync(he);
    }

    private Task<IActionResult> SaveAsync(int id, string nameEn, string nameHe, Action<K.BlueprintsConstruction>? configure = null)
        => _kit.Model(K.EditorAll, K.DeskA, configure).OnPostUpdateShiftNameAsync(
            new BlueprintsModel.UpdateShiftNameRequest { ShiftTypeId = id, NameEn = nameEn, NameHe = nameHe });

    private Task<ShiftType> StoredAsync(int id) => _kit.Db.ShiftTypes.AsNoTracking().SingleAsync(s => s.Id == id);

    // ---- saving: an unchanged name is not rewritten ------------------------------------------------------------------

    [Fact]
    public async Task SavingTheNamesAsShown_ChangesNothing_ForAKeyBasedType()
    {
        AddKeyBased(KeyBased);
        Resolves(KeyBased, "Morning Shift", "משמרת בוקר");

        var result = await SaveAsync(KeyBased, "Morning Shift", "משמרת בוקר");

        Body(result).GetProperty("success").GetBoolean().Should().BeTrue("an unchanged save is not an error");
        var stored = await StoredAsync(KeyBased);
        stored.NameEn.Should().BeNull("the key keeps carrying the English name; it is not replaced by a copy of its translation");
        stored.NameHe.Should().BeNull();
        stored.NameKey.Should().Be("ShiftType_PT_F3_40_Name");
        (await _kit.AuditRowsAsync()).Should().BeEmpty("nothing was renamed");
        _kit.Cache.Verify(c => c.InvalidateMoleculeCache(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
    }

    [Fact]
    public async Task SavingTheNamesAsShown_WithSurroundingBlanks_IsStillUnchanged()
    {
        AddKeyBased(KeyBased);
        Resolves(KeyBased, "Morning Shift", "משמרת בוקר");

        await SaveAsync(KeyBased, "  Morning Shift ", " משמרת בוקר  ");

        var stored = await StoredAsync(KeyBased);
        (stored.NameEn, stored.NameHe).Should().Be((null, null));
        (await _kit.AuditRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ACustomType_ChangingOnlyTheEnglishName_WritesOnlyEnglish_AndTheHebrewColumnIsNotFilledWithACopy()
    {
        // a custom type (a name key with no resx entry): English lives in its column, Hebrew was never set (the resolver shows the English name there)
        AddCustom(CustomType, nameEn: "Extra", nameHe: null);

        var result = await SaveAsync(CustomType, "Extra 2", "Extra", RealNames);

        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        var stored = await StoredAsync(CustomType);
        stored.NameEn.Should().Be("Extra 2");
        stored.NameHe.Should().BeNull("the Hebrew text was shown as the English name and not changed: it is not stored as a copy");
        var audit = (await _kit.AuditRowsAsync()).Should().ContainSingle().Subject;
        audit.Action.Should().Be("ShiftTypeRenamed");
        audit.Description.Should().Contain("English 'Extra' -> 'Extra 2'").And.Contain("Hebrew 'Extra' -> 'Extra'");
        _kit.Cache.Verify(c => c.InvalidateMoleculeCache(K.Molecule1, K.Alhut), Times.Once);
    }

    [Fact]
    public async Task ACustomType_ChangingOnlyTheHebrewName_WritesOnlyHebrew()
    {
        AddCustom(CustomType, nameEn: "Extra", nameHe: "תוספת");

        await SaveAsync(CustomType, "Extra", "תוספת 2", RealNames);

        var stored = await StoredAsync(CustomType);
        (stored.NameEn, stored.NameHe).Should().Be(("Extra", "תוספת 2"));
    }

    [Fact]
    public async Task ACustomType_ChangingBothNames_WritesBoth()
    {
        AddCustom(CustomType, nameEn: "Extra", nameHe: "תוספת");

        await SaveAsync(CustomType, "Dawn", "שחר", RealNames);

        var stored = await StoredAsync(CustomType);
        (stored.NameEn, stored.NameHe).Should().Be(("Dawn", "שחר"));
        (await _kit.AuditRowsAsync()).Should().ContainSingle();
    }

    // ---- D24: a built-in name (the system translation supplies it) cannot be renamed here: refused, nothing written ----

    [Theory]
    [InlineData("Dawn Shift", "משמרת בוקר")]   // English only
    [InlineData("Morning Shift", "משמרת שחר")]  // Hebrew only
    [InlineData("Dawn", "שחר")]                  // both
    public async Task RenamingABuiltInName_IsRefused_WithTheLocalizedNote_AndNothingIsWritten(string nameEn, string nameHe)
    {
        // the resolver answers the same names whatever the columns say = the system translation supplies them (the resx wins the lookup)
        AddKeyBased(KeyBased);
        Resolves(KeyBased, "Morning Shift", "משמרת בוקר");

        var result = await SaveAsync(KeyBased, nameEn, nameHe);

        var json = result.Should().BeOfType<JsonResult>().Subject;
        json.StatusCode.Should().Be(409);
        Body(result).GetProperty("success").GetBoolean().Should().BeFalse();
        Body(result).GetProperty("error").GetString().Should().Be(K.RealLocalizer()["Blueprints_RenameBuiltIn"].Value);
        var stored = await StoredAsync(KeyBased);
        (stored.NameEn, stored.NameHe).Should().Be((null, null));
        (await _kit.AuditRowsAsync()).Should().BeEmpty("a refused rename is not audited");
        _kit.Cache.Verify(c => c.InvalidateMoleculeCache(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
        _kit.Localization.Verify(l => l.UpsertOverrideAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task TheRefusalNote_IsInTheViewersLanguage_AndSaysSo()
    {
        AddKeyBased(KeyBased);
        Resolves(KeyBased, "Morning Shift", "משמרת בוקר");

        K.UseCulture("en-US");
        var english = Body(await SaveAsync(KeyBased, "Dawn", "שחר")).GetProperty("error").GetString();
        K.UseCulture("he-IL");
        var hebrew = Body(await SaveAsync(KeyBased, "Dawn", "שחר")).GetProperty("error").GetString();

        english.Should().Contain("built-in").And.Contain("translation").And.NotBe("Blueprints_RenameBuiltIn");
        hebrew.Should().NotBe(english).And.NotBe("Blueprints_RenameBuiltIn").And.MatchRegex("[\\u05D0-\\u05EA]", "Hebrew text");
        hebrew.Should().NotContain("חברה", "Hebrew company wording is desk (דסק), never חברה");
    }

    [Fact]
    public async Task WithTheRealResolver_RenamingABuiltInResxName_IsRefused()
    {
        AddKeyBased(RealResxType, key: "EVENING", nameKey: "ShiftType_EVENING_Name");

        var result = await SaveAsync(RealResxType, "Late", "מאוחר", RealNames);

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(409);
        var stored = await StoredAsync(RealResxType);
        (stored.NameEn, stored.NameHe).Should().Be((null, null));
        (await _kit.AuditRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ACompanyScopedType_WithAKey_IsRenameable_BecauseTheCompanyOverrideWinsOverTheTranslation()
    {
        // the handler also writes the company override for the key, which the resolver reads BEFORE the resx: the rename shows
        AddKeyBased(CompanyKeyBased, ShiftScope.Company);
        Resolves(CompanyKeyBased, "Evening Shift", "משמרת ערב");

        var result = await SaveAsync(CompanyKeyBased, "Late Shift", "משמרת ערב");

        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        _kit.Localization.Verify(l => l.UpsertOverrideAsync(K.DeskA, "en-US", "ShiftType_PT_F3_41_Name", "Late Shift", K.EditorAll), Times.Once);
    }

    [Fact]
    public void TheBuiltInNote_ExistsInBothLanguages()
    {
        K.UseCulture("en-US");
        var english = K.RealLocalizer()["Blueprints_RenameBuiltIn"];
        K.UseCulture("he-IL");
        var hebrew = K.RealLocalizer()["Blueprints_RenameBuiltIn"];

        english.ResourceNotFound.Should().BeFalse();
        hebrew.ResourceNotFound.Should().BeFalse();
        english.Value.Should().NotBe(hebrew.Value);
    }

    [Fact]
    public async Task ACompanyScopedKeyBasedType_UnchangedSave_UpsertsNoOverride()
    {
        AddKeyBased(CompanyKeyBased, ShiftScope.Company);
        Resolves(CompanyKeyBased, "Evening Shift", "משמרת ערב");

        await SaveAsync(CompanyKeyBased, "Evening Shift", "משמרת ערב");

        _kit.Localization.Verify(l => l.UpsertOverrideAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never,
            "the override table is not seeded with the translations of a name nobody changed");
        var stored = await StoredAsync(CompanyKeyBased);
        (stored.NameEn, stored.NameHe).Should().Be((null, null));
    }

    [Fact]
    public async Task ACompanyScopedKeyBasedType_ChangedHebrew_UpsertsOnlyTheHebrewOverride()
    {
        AddKeyBased(CompanyKeyBased, ShiftScope.Company);
        Resolves(CompanyKeyBased, "Evening Shift", "משמרת ערב");

        await SaveAsync(CompanyKeyBased, "Evening Shift", "משמרת לילה");

        _kit.Localization.Verify(l => l.UpsertOverrideAsync(K.DeskA, "he-IL", "ShiftType_PT_F3_41_Name", "משמרת לילה", K.EditorAll), Times.Once);
        _kit.Localization.Verify(l => l.UpsertOverrideAsync(It.IsAny<int>(), "en-US", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task AMoleculeTypeWhoseNamesAreItsColumns_BehavesTheSame()
    {
        // the browser case: ShiftType_CUSTOM_..._Name is a key with no resx entry; the names are the columns. Unchanged = untouched,
        // changed = written (the audit row still carries the shown names).
        _kit.Db.ShiftTypes.Add(new ShiftType
        {
            Id = 43, Key = "CUSTOM_MANAGER_NOON", Scope = ShiftScope.Molecule, MoleculeId = K.Molecule1, JobTypeId = K.Alhut,
            NameKey = "ShiftType_CUSTOM_MANAGER_NOON_Name", NameEn = "Manager noon", NameHe = "צהריים מנהל",
            Start = new TimeOnly(12, 0), End = new TimeOnly(16, 0)
        });
        _kit.Db.SaveChanges();
        _kit.Db.ChangeTracker.Clear();

        await SaveAsync(43, "Manager noon", "צהריים מנהל");
        (await _kit.AuditRowsAsync()).Should().BeEmpty();

        await SaveAsync(43, "Manager noon 2", "צהריים מנהל");
        (await StoredAsync(43)).NameEn.Should().Be("Manager noon 2");
        (await _kit.AuditRowsAsync()).Should().ContainSingle().Which.Description.Should().Contain("English 'Manager noon' -> 'Manager noon 2'");
    }

    [Fact]
    public async Task ARefusedRename_StillWritesNothing()
    {
        // the edit check comes first, as before: the Alhut-only editor may not rename a Text type, whatever the text
        var result = await _kit.Model(K.EditorAlhut).OnPostUpdateShiftNameAsync(
            new BlueprintsModel.UpdateShiftNameRequest { ShiftTypeId = K.StMorningText, NameEn = "x", NameHe = "y" });

        result.Should().BeOfType<JsonResult>().Which.StatusCode.Should().Be(403);
        (await _kit.AuditRowsAsync()).Should().BeEmpty();
    }

    // ---- the dialog's prefill: the current name in each language -------------------------------------------------------

    [Theory]
    [InlineData("en-US")]
    [InlineData("he-IL")]
    public async Task TheRowCarriesTheCurrentNameInBothLanguages_WhateverTheViewersLanguage(string viewerCulture)
    {
        AddKeyBased(KeyBased);
        Resolves(KeyBased, "Morning Shift", "משמרת בוקר");
        K.UseCulture(viewerCulture);
        var model = _kit.Model(K.EditorAll);

        await model.OnGetAsync();

        var row = model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == KeyBased));
        row.CurrentNameEn.Should().Be("Morning Shift");
        row.CurrentNameHe.Should().Be("משמרת בוקר");
        row.CurrentNameEn.Should().NotContain("ShiftType_", "the dialog shows the name, not the resource key");
    }

    [Fact]
    public async Task TheCurrentNames_ComeFromTheResolverNotTheColumns_AndForTheNameKeyRowsOnly()
    {
        // StMorningAlhut: key-based with columns "Morning"/"בוקר"; the resolver is asked, so an override/resx value wins over the columns
        Resolves(K.StMorningAlhut, "Morning (override)", "בוקר (דרישה)");
        var model = _kit.Model(K.EditorAll);

        await model.OnGetAsync();

        var keyed = model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == K.StMorningAlhut));
        (keyed.CurrentNameEn, keyed.CurrentNameHe).Should().Be(("Morning (override)", "בוקר (דרישה)"));
        var noKey = model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == K.StCustomAlhut));
        (noKey.CurrentNameEn, noKey.CurrentNameHe).Should().Be((string.Empty, string.Empty), "a row without an Edit name button needs no dialog values");
    }

    // ---- with the REAL resolver (the resx lookup follows the UI culture, whatever culture it is asked for) ---------------

    private static void RealNames(K.BlueprintsConstruction p)
        => p.Names = new CompanyLocalizationService(p.Db, new MemoryCache(new MemoryCacheOptions()), NullLogger<CompanyLocalizationService>.Instance,
            Mock.Of<IAuditLogService>(), K.RealLocalizer());

    [Fact]
    public async Task WithTheRealResolver_TheHebrewNameIsTheHebrewResx_EvenInAnEnglishUi_AndViceVersa()
    {
        AddKeyBased(RealResxType, key: "EVENING", nameKey: "ShiftType_EVENING_Name");

        foreach (var viewerCulture in new[] { "en-US", "he-IL" })
        {
            K.UseCulture(viewerCulture);
            var model = _kit.Model(K.EditorAll, K.DeskA, RealNames);
            await model.OnGetAsync();

            var row = model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == RealResxType));
            row.CurrentNameEn.Should().Be("Evening Shift", "the English resx, in a {0} UI", viewerCulture);
            row.CurrentNameHe.Should().Be("משמרת ערב", "the Hebrew resx, in a {0} UI", viewerCulture);
            CultureInfo.CurrentUICulture.Name.Should().Be(viewerCulture, "asking for the other language must not leak into the request's culture");
        }
    }

    [Fact]
    public async Task TheRow_KnowsWhichNamesAreBuiltIn_ResxBackedYes_CustomNo_CompanyScopedWithAKeyNo()
    {
        AddKeyBased(RealResxType, key: "EVENING", nameKey: "ShiftType_EVENING_Name");
        AddCustom(CustomType, nameEn: "Extra", nameHe: "תוספת");
        AddKeyBased(CompanyKeyBased, ShiftScope.Company, key: "NOON", nameKey: "ShiftType_NOON_Name");

        foreach (var viewerCulture in new[] { "en-US", "he-IL" })
        {
            K.UseCulture(viewerCulture);
            var model = _kit.Model(K.EditorAll, K.DeskA, RealNames);
            await model.OnGetAsync();

            model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == RealResxType)).NameIsBuiltIn
                .Should().BeTrue("the Evening name comes from the system translation (a {0} UI)", viewerCulture);
            model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == CustomType)).NameIsBuiltIn.Should().BeFalse("a custom name is the user's own");
            model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == CompanyKeyBased)).NameIsBuiltIn
                .Should().BeFalse("a company-scoped type is renamed through the company override, which wins over the translation");
            model.RowViewModelFor(model.ShiftTypes.Single(s => s.Id == K.StCustomAlhut)).NameIsBuiltIn.Should().BeFalse("no name key, no dialog");
        }
    }

    [Fact]
    public async Task WithTheRealResolver_SavingTheShownNamesOfAResxBackedType_WritesNothing()
    {
        AddKeyBased(RealResxType, key: "EVENING", nameKey: "ShiftType_EVENING_Name");

        await SaveAsync(RealResxType, "Evening Shift", "משמרת ערב", RealNames);

        var stored = await StoredAsync(RealResxType);
        (stored.NameEn, stored.NameHe).Should().Be((null, null), "the built-in key keeps supplying the names");
        (await _kit.AuditRowsAsync()).Should().BeEmpty();
    }
}
