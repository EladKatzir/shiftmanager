using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using ShiftManager.Tests.Helpers;
using Xunit;
using K = ShiftManager.Tests.Helpers.TabsEditorKit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// Plan 11, C1 gap 4: the two new POST handlers (<c>Move</c>, <c>SetActive</c>) re-verify the molecule of the tab they are given
/// (IDOR), exactly as the delete handler does. A refused caller changes nothing and writes no audit row; a bad delta or an unknown
/// tab id is refused with its own status.
/// </summary>
public sealed class ShiftTabPageAuthorizationTests : IAsyncLifetime
{
    private K _kit = null!;
    private int _own; // a tab of M1
    private int _foreign; // a tab of M3 (another molecule, another area)

    public async Task InitializeAsync()
    {
        _kit = await K.CreateAsync();
        _own = (await _kit.AddTabAsync(K.M1, K.J10, "Own", 0)).Id;
        await _kit.AddTabAsync(K.M1, K.J10, "Own2", 1);
        _foreign = (await _kit.AddTabAsync(K.M3, K.J10, "Foreign", 0)).Id;
        await _kit.AddTabAsync(K.M3, K.J10, "Foreign2", 1);
    }

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    private async Task NothingChangedAsync()
    {
        (await _kit.TabsAsync(K.M1, K.J10)).Select(t => (t.SortOrder, t.IsActive)).Should().Equal((0, true), (1, true));
        (await _kit.TabsAsync(K.M3, K.J10)).Select(t => (t.SortOrder, t.IsActive)).Should().Equal((0, true), (1, true));
        _kit.AuditCalls().Should().BeEmpty();
        _kit.Hub.Verify(h => h.NotifyTabsAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Move_OnAnotherMoleculesTab_IsForbidden_AndChangesNothing()
    {
        var page = _kit.Page(new[] { K.M1 });

        (await page.OnPostMoveAsync(_foreign, "1")).Should().BeOfType<ForbidResult>();

        await NothingChangedAsync();
    }

    [Fact]
    public async Task SetActive_OnAnotherMoleculesTab_IsForbidden_AndChangesNothing()
    {
        var page = _kit.Page(new[] { K.M1 });

        (await page.OnPostSetActiveAsync(_foreign, false)).Should().BeOfType<ForbidResult>();

        await NothingChangedAsync();
    }

    [Fact]
    public async Task Move_WithoutTheGrant_IsForbidden_AndChangesNothing()
    {
        var page = _kit.Page(Array.Empty<int>());

        (await page.OnPostMoveAsync(_own, "1")).Should().BeOfType<ForbidResult>();

        await NothingChangedAsync();
    }

    [Fact]
    public async Task SetActive_WithoutTheGrant_IsForbidden_AndChangesNothing()
    {
        var page = _kit.Page(Array.Empty<int>());

        (await page.OnPostSetActiveAsync(_own, false)).Should().BeOfType<ForbidResult>();

        await NothingChangedAsync();
    }

    [Fact]
    public async Task Move_WithADeltaOtherThanPlusOrMinusOne_IsABadRequest()
    {
        var page = _kit.Page(new[] { K.M1 });

        foreach (var delta in new[] { "0", "2", "-2", "", "abc", "1.0", "1 1" })
            (await page.OnPostMoveAsync(_own, delta)).Should().BeOfType<BadRequestResult>($"delta {delta}");

        await NothingChangedAsync();
    }

    [Fact]
    public async Task AnUnknownTabId_IsNotFound_OnBothHandlers()
    {
        var page = _kit.Page(new[] { K.M1 });

        (await page.OnPostMoveAsync(99_999, "1")).Should().BeOfType<NotFoundResult>();
        (await page.OnPostSetActiveAsync(99_999, false)).Should().BeOfType<NotFoundResult>();

        await NothingChangedAsync();
    }
}
