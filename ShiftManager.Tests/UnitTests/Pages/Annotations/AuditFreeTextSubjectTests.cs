using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// PT-23: a Free Text audit row on a PERSON's day carries that person as its <c>SubjectUserId</c> (so "everything that
/// touched this person" finds it); the header row, and every other annotation row, stays subject-less. The row still holds
/// ids, kinds and the text LENGTH, never the text.
/// </summary>
public sealed class AuditFreeTextSubjectTests : IAsyncLifetime
{
    private H _h = null!;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private Task<IActionResult> PostAsync(int userId, CellAnchor a, string? text, int? baseVersion)
    {
        var body = H.AnchorBody(a);
        body["text"] = text;
        body["baseVersion"] = baseVersion;
        return _h.PostAsync(userId, body, s => new FreeTextModel(s), p => p.OnPostAsync());
    }

    [Fact]
    public async Task SavingAPersonDay_NamesThatPersonAsTheSubject_AndKeepsTheTextOut()
    {
        var own = H.Person(H.ShiftsM1, W.PEmployee);

        H.StatusOf(await PostAsync(W.PEmployee, own, "away in the morning", 0)).Should().Be(200);

        var row = (await _h.AuditRowsAsync()).Single();
        row.Action.Should().Be("CalendarFreeTextSaved");
        row.SubjectUserId.Should().Be(W.PEmployee);
        row.Description.Should().NotContain("away in the morning");
    }

    [Fact]
    public async Task ClearingAPersonDay_NamesThatPersonAsTheSubject_Too()
    {
        var own = H.Person(H.ShiftsM1, W.PEmployee);
        H.StatusOf(await PostAsync(W.PEmployee, own, "first", 0)).Should().Be(200);

        H.StatusOf(await PostAsync(W.PEmployee, own, "", 1)).Should().Be(200);

        var rows = await _h.AuditRowsAsync();
        rows.Select(r => r.Action).Should().Equal("CalendarFreeTextSaved", "CalendarFreeTextCleared");
        rows.Should().OnlyContain(r => r.SubjectUserId == W.PEmployee);
    }

    [Fact]
    public async Task SavingTheDateHeader_HasNoSubject()
    {
        H.StatusOf(await PostAsync(W.PMoleculeAdmin, H.Header(H.ShiftsM1), "header plan", 0)).Should().Be(200);

        (await _h.AuditRowsAsync()).Single().SubjectUserId.Should().BeNull("a header is about no one");
    }
}
