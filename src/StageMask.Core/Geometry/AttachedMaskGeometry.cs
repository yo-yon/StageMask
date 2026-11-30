using System;
using StageMask.Core.Settings;

namespace StageMask.Core.Geometry;

/// <summary>
/// ウィンドウに追従する手動マスクの座標計算。
/// マスクはウィンドウの近いほうの端(左右・上下)からの距離で覚える。
/// ウィンドウの大きさを変えたときに、右上のボタンや下のステータスバーなど、端に付いている部分を隠し続けられるようにするため。
/// </summary>
public static class AttachedMaskGeometry
{
    /// <summary>ウィンドウの位置(物理ピクセル)から、マスクの画面上の位置を求める。</summary>
    public static RectD ToScreen(ManualMask m, RectD window)
    {
        double x = m.AnchorRight ? window.Right - m.X - m.Width : window.X + m.X;
        double y = m.AnchorBottom ? window.Bottom - m.Y - m.Height : window.Y + m.Y;
        return new RectD(x, y, m.Width, m.Height);
    }

    /// <summary>画面上の位置(物理ピクセル)を、ウィンドウからの距離にして m に書き込む。近いほうの端を基準にする。</summary>
    public static void SetFromScreen(ManualMask m, RectD screen, RectD window)
    {
        m.Width = (int)Math.Round(screen.Width);
        m.Height = (int)Math.Round(screen.Height);
        double cx = screen.X + screen.Width / 2, cy = screen.Y + screen.Height / 2;
        m.AnchorRight = cx > window.X + window.Width / 2;
        m.AnchorBottom = cy > window.Y + window.Height / 2;
        m.X = (int)Math.Round(m.AnchorRight ? window.Right - screen.Right : screen.X - window.X);
        m.Y = (int)Math.Round(m.AnchorBottom ? window.Bottom - screen.Bottom : screen.Y - window.Y);
    }
}
