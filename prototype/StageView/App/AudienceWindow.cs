using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using StageView.Core;

namespace StageView.App;

/// <summary>視聴者に見せる画面。公開が済んだ1枚だけを映す。</summary>
internal sealed class AudienceWindow : Window
{
    private sealed class CaptionLayer : FrameworkElement
    {
        public IReadOnlyList<Caption> Caps = Array.Empty<Caption>();
        protected override void OnRender(DrawingContext dc) => CaptionPainter.Draw(dc, Caps);
    }

    private readonly Image _img = new() { Stretch = Stretch.Fill };
    private readonly CaptionLayer _caps = new();
    private readonly Canvas _surface = new() { ClipToBounds = true };
    private readonly Polygon _cursor = new()
    {
        Points = new PointCollection { new(0, 0), new(0, 18), new(4.5, 14), new(7.5, 20.5), new(10.5, 19), new(7.5, 13), new(13, 13) },
        Fill = Brushes.White, Stroke = Brushes.Black, StrokeThickness = 1.2, Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock _msg = new() { Foreground = Brushes.White, FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(30) };
    private readonly Border _blank;
    private WriteableBitmap? _bmp;
    private Monitor? _target;

    public AudienceWindow(Monitor? target, bool rehearsal = false)
    {
        _target = target;
        Title = rehearsal ? "StageView リハーサル(視聴者にはこう見える)" : "StageView 視聴者の画面";
        Background = Brushes.Black;
        ShowActivated = false;
        Width = 1000; Height = 600;
        if (target is not null) { WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true; }
        _surface.Children.Add(_img); _surface.Children.Add(_caps); _surface.Children.Add(_cursor);
        _blank = new Border { Background = Brushes.Black, Child = _msg };
        var root = new Grid { UseLayoutRounding = true };
        root.Children.Add(new Viewbox { Child = _surface }); root.Children.Add(_blank);
        if (rehearsal) root.Children.Add(new Border
        {
            Background = Brushes.Firebrick, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(14, 4, 14, 4),
            Child = new TextBlock { Text = "リハーサル中(画面共有や録画には映りません)", Foreground = Brushes.White, FontWeight = FontWeights.Bold },
        });
        Content = root;
        Blank("準備中");
        SourceInitialized += (_, _) =>
        {
            // リハーサルの見本は、初めて見る文字もそのまま出る。間違って共有しても映らないようにする
            if (rehearsal) Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE);
            if (_target is { } t) Native.SetWindowPos(Handle, IntPtr.Zero, t.Bounds.X, t.Bounds.Y, t.Bounds.W, t.Bounds.H, 0x0010 | 0x0004);
        };
    }

    private IntPtr Handle => new WindowInteropHelper(this).Handle;
    public Box ScreenBounds => Native.GetWindowRect(Handle, out var r) ? new Box(r.L, r.T, r.R - r.L, r.B - r.T) : default;

    public void Blank(string? reason)
    {
        _msg.Text = reason ?? "";
        _blank.Visibility = reason is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void Show(Published p)
    {
        var f = p.Frame;
        if (_bmp is null || _bmp.PixelWidth != f.W || _bmp.PixelHeight != f.H)
        {
            _bmp = new WriteableBitmap(f.W, f.H, 96, 96, PixelFormats.Bgr32, null);
            _img.Source = _bmp;
            foreach (var e in new FrameworkElement[] { _surface, _img, _caps }) { e.Width = f.W; e.Height = f.H; }
        }
        _bmp.WritePixels(new Int32Rect(0, 0, f.W, f.H), f.Px, f.W * 4, 0);
        _caps.Caps = p.Captions;
        _caps.InvalidateVisual();
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        bool same = Math.Abs(ActualWidth * dpi - f.W) < 1.5;
        RenderOptions.SetBitmapScalingMode(_img, same ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
    }

    /// <summary>マウスの位置だけは OCR を待たずに動かす(画像の切り替わりが遅れても、手の動きは滑らかに見えるように)。</summary>
    public void MoveCursor(Box source)
    {
        if (!Native.GetCursorPos(out var c) || c.X < source.X || c.Y < source.Y || c.X >= source.Right || c.Y >= source.Bottom) { _cursor.Visibility = Visibility.Collapsed; return; }
        double k = Math.Max(1, source.H / 1080.0);
        _cursor.RenderTransform = new ScaleTransform(k, k);
        Canvas.SetLeft(_cursor, c.X - source.X); Canvas.SetTop(_cursor, c.Y - source.Y);
        _cursor.Visibility = Visibility.Visible;
    }
}
