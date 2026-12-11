// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A change of the menu entries while a menu is open does not tear the open menu down: the bar is drawn again once the menu has
/// closed. A periodic add-on update reached the bar in the middle of a person's use of the app menu.</summary>
public class MenuRefreshGateTests
{
    private sealed class Bar
    {
        public bool Open;
        public int Draws;
        public MenuRefreshGate Gate;
        public Bar() { Gate = new MenuRefreshGate(() => Open, () => Draws++); }
    }

    [Fact]
    public void WithNoMenuOpen_AChangeDrawsTheBarAtOnce()
    {
        var bar = new Bar();
        bar.Gate.Request();
        Assert.Equal(1, bar.Draws);
        Assert.False(bar.Gate.Pending);
    }

    [Fact]
    public void WithAMenuOpen_AChangeDrawsNothing_AndTheBarIsDrawnOnceAfterTheMenuCloses()
    {
        var bar = new Bar { Open = true };
        bar.Gate.Request();
        bar.Gate.Request();   // the add-on update removes an entry and adds it again: two changes
        Assert.Equal(0, bar.Draws);
        Assert.True(bar.Gate.Pending);
        bar.Gate.MenuClosed();   // still open: another menu was opened
        Assert.Equal(0, bar.Draws);
        bar.Open = false;
        bar.Gate.MenuClosed();
        Assert.Equal(1, bar.Draws);
        Assert.False(bar.Gate.Pending);
        bar.Gate.MenuClosed();   // nothing waits any more
        Assert.Equal(1, bar.Draws);
    }

    [Fact]
    public void ACloseWithNothingWaiting_DrawsNothing()
    {
        var bar = new Bar { Open = true };
        bar.Open = false;
        bar.Gate.MenuClosed();
        Assert.Equal(0, bar.Draws);
    }

    [Fact]
    public void LeavingTheWorld_DrawsAtOnceEvenWithAMenuOpen_AndDropsTheWaitingDraw()
    {
        var bar = new Bar { Open = true };
        bar.Gate.Request();
        bar.Gate.Force();
        Assert.Equal(1, bar.Draws);
        Assert.False(bar.Gate.Pending);
        bar.Open = false;
        bar.Gate.MenuClosed();
        Assert.Equal(1, bar.Draws);
    }
}
