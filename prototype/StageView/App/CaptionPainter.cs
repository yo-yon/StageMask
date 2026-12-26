using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using StageView.Core;

namespace StageView.App;

/// <summary>隠した文字の代わりの名前(「サイト 1」など)を、元の文字とほぼ同じ大きさ・色で書く。</summary>
internal static class CaptionPainter
{
    private static readonly Typeface Face = new(new FontFamily("Yu Gothic UI, Meiryo UI, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public static void Draw(DrawingContext dc, IReadOnlyList<Caption> caps)
    {
        foreach (var c in caps)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(c.Fg >> 16), (byte)(c.Fg >> 8), (byte)c.Fg));
            double size = Math.Clamp(c.Box.H * 0.72, 8, 60);
            var t = new FormattedText(c.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, brush, 1.0)
            { MaxTextWidth = Math.Max(20, c.Box.W - 4), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(t, new Point(c.Box.X + 3, c.Box.Y + (c.Box.H - t.Height) / 2));
        }
    }
}
