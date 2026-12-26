using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StageView.Core;

namespace StageView.App;

/// <summary>本番の前に、視聴者へそのまま見せる文字を必ず一度見てもらう画面。取り込みには映らない。</summary>
internal sealed class ConfirmWindow : Window
{
    private readonly List<(string Text, CheckBox Box)> _items = new();
    public IEnumerable<string> ToHide => _items.Where(i => i.Box.IsChecked != true).Select(i => i.Text);
    public int Count => _items.Count;
    public Button Go { get; } = new() { Content = "この内容で本番を始める", Padding = new Thickness(16, 6, 16, 6) };

    public ConfirmWindow(IReadOnlyList<(string Text, string? Near, BitmapSource? Picture)> shown, bool memoEmpty)
    {
        Title = "本番の前の確認"; Width = 620; Height = 700;
        SourceInitialized += (_, _) => Native.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, Native.WDA_EXCLUDEFROMCAPTURE);
        var dock = new DockPanel { Margin = new Thickness(14) };
        var head = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), FontSize = 14,
            Text = $"次の {shown.Count} 件は、視聴者にそのまま見えます。顧客名・人名・環境名が混ざっていたら、チェックを外してください(隠れます)。\nここにない文字は、すべて隠れます。"
                 + (memoEmpty ? "\n\n注意: 映してはいけない言葉のメモが空です。" : ""),
        };
        DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        Go.Click += (_, _) => { DialogResult = true; };
        foot.Children.Add(Go);
        foot.Children.Add(new Button { Content = "戻る", IsCancel = true, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(8, 0, 0, 0) });
        DockPanel.SetDock(foot, Dock.Bottom); dock.Children.Add(foot);
        var list = new StackPanel();
        // メモの言葉に似たものと、2回の読み取りが食い違ったものを先頭に出し、見落としにくくする
        foreach (var (text, near, pic) in shown.OrderBy(s => s.Near is null))
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            if (pic is not null) line.Children.Add(new Image { Source = pic, MaxHeight = 24, MaxWidth = 220, Margin = new Thickness(0, 0, 10, 0) });
            line.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            if (near is not null) line.Children.Add(new TextBlock { Text = "  ← " + near, Foreground = Brushes.Firebrick, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            var c = new CheckBox { Content = line, IsChecked = true, Margin = new Thickness(0, 3, 0, 3) };
            _items.Add((text, c)); list.Children.Add(c);
        }
        dock.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;
    }
}
