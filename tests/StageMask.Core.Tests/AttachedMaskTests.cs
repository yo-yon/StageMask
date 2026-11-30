using StageMask.Core.Geometry;
using StageMask.Core.Settings;
using Xunit;

namespace StageMask.Core.Tests;

public class AttachedMaskTests
{
    [Fact]
    public void TopLeftMask_FollowsMove()
    {
        var m = new ManualMask();
        AttachedMaskGeometry.SetFromScreen(m, new RectD(110, 220, 50, 20), new RectD(100, 200, 800, 600));
        Assert.False(m.AnchorRight);
        Assert.False(m.AnchorBottom);
        Assert.Equal(new RectD(310, 520, 50, 20), AttachedMaskGeometry.ToScreen(m, new RectD(300, 500, 800, 600)));
    }

    [Fact]
    public void BottomRightMask_StaysAtCornerOnResize()
    {
        var m = new ManualMask();
        // ウィンドウ(0,0)-(800,600) の右下 10px 内側に 100x30 のマスク
        AttachedMaskGeometry.SetFromScreen(m, new RectD(690, 560, 100, 30), new RectD(0, 0, 800, 600));
        Assert.True(m.AnchorRight);
        Assert.True(m.AnchorBottom);
        // ウィンドウを 1200x900 に広げても、右下 10px 内側のまま
        Assert.Equal(new RectD(1090, 860, 100, 30), AttachedMaskGeometry.ToScreen(m, new RectD(0, 0, 1200, 900)));
    }

    [Fact]
    public void RoundTrip_IsStable()
    {
        var m = new ManualMask();
        var window = new RectD(-1920, 40, 1600, 900);
        var screen = new RectD(-400, 100, 300, 40);
        AttachedMaskGeometry.SetFromScreen(m, screen, window);
        Assert.Equal(screen, AttachedMaskGeometry.ToScreen(m, window));
    }

    [Fact]
    public void OldSettings_WithoutAttachFields_StayScreenFixed()
    {
        var s = SettingsStore.Deserialize("{\"ManualMasks\":[{\"Label\":\"a\",\"X\":1,\"Y\":2,\"Width\":3,\"Height\":4}]}");
        Assert.NotNull(s);
        Assert.False(s!.ManualMasks[0].IsAttached);
        Assert.NotNull(s.MaskedMonitors);
    }
}
