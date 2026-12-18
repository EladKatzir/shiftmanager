using System.Globalization;
using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Binders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;
using TabsIndexModel = ShiftManager.Pages.Admin.Organization.Tabs.IndexModel;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11 lane-4 bug PB-2: in Hebrew the "Move earlier" button of the Tabs page answered HTTP 400. The button posts
/// <c>delta=-1</c>; the form model binder parsed an <c>int</c> parameter in the request culture, and he-IL writes its minus sign as
/// LRM + hyphen, so a plain <c>-1</c> did not parse (the handler then saw 0). The posted move is therefore read as TEXT and parsed
/// without a culture. These tests run the handler under he-IL and en-US (and a culture whose minus sign is U+2212) with the plain
/// form of the number and with the LRM form, and bind the posted text to the handler's real parameter the way the page does.
/// </summary>
public sealed class ShiftTabMoveCultureTests : IAsyncLifetime
{
    private K _kit = null!;
    private int _first;
    private int _second;
    private int _third;

    public async Task InitializeAsync()
    {
        _kit = await K.CreateAsync();
        _first = (await _kit.AddTabAsync(K.M1, K.J10, "First", 0)).Id;
        _second = (await _kit.AddTabAsync(K.M1, K.J10, "Second", 1)).Id;
        _third = (await _kit.AddTabAsync(K.M1, K.J10, "Third", 2)).Id;
    }

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private async Task<List<int>> OrderAsync() => (await _kit.TabsAsync(K.M1, K.J10)).Select(t => t.Id).ToList();

    // ---- the parse: no culture in it ----

    [Theory]
    [InlineData("1", 1)]
    [InlineData("+1", 1)]
    [InlineData("-1", -1)]
    [InlineData("\u200E-1", -1)] // he-IL's own spelling of minus one: LRM + hyphen
    [InlineData("\u200F-1", -1)]
    [InlineData("\u061C-1", -1)]
    [InlineData("-1\u200E", -1)]
    [InlineData(" -1 ", -1)]
    [InlineData(" 1", 1)]
    public void TheMoveIsReadWithoutACulture(string posted, int expected)
    {
        foreach (var culture in new[] { "he-IL", "en-US", "sv-SE", "ar-SA", "fa-IR", "" })
        {
            using var _ = UiCulture.Set(culture);

            TabsIndexModel.TryParseMoveDelta(posted, out var delta).Should().BeTrue($"'{posted}' under '{culture}'");
            delta.Should().Be(expected, $"'{posted}' under '{culture}'");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("2")]
    [InlineData("-2")]
    [InlineData("11")]
    [InlineData("-")]
    [InlineData("--1")]
    [InlineData("- 1")]
    [InlineData("1-")]
    [InlineData("1.0")]
    [InlineData("1,0")]
    [InlineData("abc")]
    [InlineData("\u2212" + "1")] // U+2212 MINUS SIGN: the page never writes it, so it is not a direction
    [InlineData("\u0661")] // an Arabic-Indic one
    [InlineData("-\u200E1")] // a mark inside the number is not padding
    public void AnythingElse_IsRefused_InEveryCulture(string? posted)
    {
        foreach (var culture in new[] { "he-IL", "en-US", "sv-SE", "" })
        {
            using var _ = UiCulture.Set(culture);

            TabsIndexModel.TryParseMoveDelta(posted, out var delta).Should().BeFalse($"'{posted}' under '{culture}'");
            delta.Should().Be(0);
        }
    }

    // ---- the handler, end to end under each culture ----

    [Theory]
    [InlineData("he-IL", "-1")]
    [InlineData("he-IL", "\u200E-1")]
    [InlineData("en-US", "-1")]
    [InlineData("en-US", "\u200E-1")]
    [InlineData("sv-SE", "-1")]
    public async Task MoveEarlier_Works_UnderTheCulture(string culture, string posted)
    {
        using var _ = UiCulture.Set(culture);
        var page = _kit.Page(new[] { K.M1 });

        var result = await page.OnPostMoveAsync(_second, posted);

        result.Should().BeOfType<RedirectToPageResult>($"'{posted}' under '{culture}' is a move earlier, not a bad request");
        (await OrderAsync()).Should().Equal(_second, _first, _third);
        _kit.AuditCalls().Should().ContainSingle().Which.Description.Should().Contain("earlier");
    }

    [Theory]
    [InlineData("he-IL", "1")]
    [InlineData("he-IL", "+1")]
    [InlineData("en-US", "1")]
    public async Task MoveLater_Works_UnderTheCulture(string culture, string posted)
    {
        using var _ = UiCulture.Set(culture);
        var page = _kit.Page(new[] { K.M1 });

        var result = await page.OnPostMoveAsync(_second, posted);

        result.Should().BeOfType<RedirectToPageResult>();
        (await OrderAsync()).Should().Equal(_first, _third, _second);
        _kit.AuditCalls().Should().ContainSingle().Which.Description.Should().Contain("later");
    }

    [Theory]
    [InlineData("he-IL")]
    [InlineData("en-US")]
    public async Task ABadMove_IsStillABadRequest_AndChangesNothing(string culture)
    {
        using var _ = UiCulture.Set(culture);
        var page = _kit.Page(new[] { K.M1 });

        foreach (var posted in new string?[] { null, "", "0", "2", "-2", "abc", "\u2212" + "1" })
            (await page.OnPostMoveAsync(_second, posted)).Should().BeOfType<BadRequestResult>($"'{posted}'");

        (await OrderAsync()).Should().Equal(_first, _second, _third);
        _kit.AuditCalls().Should().BeEmpty();
    }

    // ---- the binder: the posted text reaches the handler as it was written ----

    private static async Task<(bool Bound, object? Value)> BindLikeThePageAsync(ParameterInfo parameter, string posted)
    {
        // what the page does for a form field: the form value provider in the request culture, a simple-type binder for the parameter
        var form = new FormCollection(new Dictionary<string, StringValues> { [parameter.Name!] = posted });
        var provider = new FormValueProvider(BindingSource.Form, form, CultureInfo.CurrentCulture);
        var metadata = new EmptyModelMetadataProvider().GetMetadataForType(parameter.ParameterType);
        var context = DefaultModelBindingContext.CreateBindingContext(
            new ActionContext { HttpContext = new DefaultHttpContext() }, provider, metadata, bindingInfo: null, modelName: parameter.Name!);
        await new SimpleTypeModelBinder(parameter.ParameterType, NullLoggerFactory.Instance).BindModelAsync(context);
        return (context.Result.IsModelSet, context.Result.Model);
    }

    [Theory]
    [InlineData("he-IL", "-1")]
    [InlineData("he-IL", "\u200E-1")]
    [InlineData("he-IL", "1")]
    [InlineData("en-US", "-1")]
    public async Task WhatTheFormPosts_IsBoundToTheHandlersRealParameter_AndTheHandlerMoves(string culture, string posted)
    {
        using var _ = UiCulture.Set(culture);
        var parameter = typeof(TabsIndexModel).GetMethod(nameof(TabsIndexModel.OnPostMoveAsync))!
            .GetParameters().Single(p => p.Name == "delta");

        var (bound, value) = await BindLikeThePageAsync(parameter, posted);

        bound.Should().BeTrue($"'{posted}' under '{culture}' must reach the handler (an int parameter loses a number whose sign the culture writes differently)");
        var page = _kit.Page(new[] { K.M1 });
        var result = await page.OnPostMoveAsync(_second, (string?)value);
        result.Should().BeOfType<RedirectToPageResult>();
        (await OrderAsync()).Should().Equal(posted.Contains('-') ? new[] { _second, _first, _third } : new[] { _first, _third, _second });
    }

    [Fact]
    public void TheMoveParameter_IsText_NotASignedNumber()
    {
        var parameter = typeof(TabsIndexModel).GetMethod(nameof(TabsIndexModel.OnPostMoveAsync))!
            .GetParameters().Single(p => p.Name == "delta");

        parameter.ParameterType.Should().Be(typeof(string),
            "a signed int is parsed by the model binder in the request culture, and he-IL's minus is LRM + hyphen (lane-4 PB-2)");
    }
}
