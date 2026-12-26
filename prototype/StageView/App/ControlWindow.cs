using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using StageView.Core;
using Frame = StageView.Core.Frame;

namespace StageView.App;

internal sealed class Row : INotifyPropertyChanged
{
    public static readonly KeyValuePair<Decision, string>[] Choices =
    {
        new(Decision.Undecided, "未定(隠す)"), new(Decision.Show, "見せる"), new(Decision.Alias, "仮の名前"), new(Decision.Hide, "帯で隠す"),
    };
    private Decision _d; private string _alias = "";
    public string Text { get; init; } = "";
    public System.Windows.Media.Imaging.BitmapSource? Picture { get; init; }
    public Decision Decision { get => _d; set { if (_d == value) return; _d = value; Raise(nameof(Decision)); } }
    public string Alias { get => _alias; set { if (_alias == value) return; _alias = value; if (value.Length > 0) _d = Decision.Alias; Raise(nameof(Alias)); Raise(nameof(Decision)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<Row>? Changed;
    private void Raise(string n) { PropertyChanged?.Invoke(this, new(n)); Changed?.Invoke(this); }
}

/// <summary>発表者の操作パネル。画面の取り込みには映らない。</summary>
internal sealed class ControlWindow : Window
{
    private readonly OcrReader _ocr = new();
    private readonly Policy _policy;
    private readonly IconMemory _icons;
    private readonly LineMemory _lines;
    private readonly Pipeline _pipe;
    private readonly ObservableCollection<Row> _rows = new();
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly ComboBox _src = new() { Width = 260 }, _dst = new() { Width = 260 };
    private readonly Button _start = new() { Content = "開始", Padding = new Thickness(16, 4, 16, 4) };
    private readonly CheckBox _pause = new() { Content = "視聴者の画面を真っ黒にする", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly CheckBox _reh = new() { Content = "リハーサル中(アイコンも覚える)", IsChecked = true };
    private readonly CheckBox _only = new() { Content = "未定の文字だけ表示", IsChecked = true, Margin = new Thickness(16, 0, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private readonly DispatcherTimer _cursorTimer;
    private ScreenSource? _source;
    private AudienceWindow? _audience;
    private CancellationTokenSource? _cts;
    private Monitor? _srcMon;
    private readonly Queue<double> _lat = new();

    public ControlWindow()
    {
        (_policy, _icons, _lines) = ProfileStore.Load();
        _pipe = new Pipeline(_ocr.ReadAsync, _policy, _icons, _lines) { Rehearsal = true };
        _pipe.NewText += () => Dispatcher.BeginInvoke(SyncRows);
        Title = "StageView 試作版"; Width = 640; Height = 760;
        Content = Build();
        SourceInitialized += (_, _) => Native.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, Native.WDA_EXCLUDEFROMCAPTURE);
        Closed += (_, _) => { Stop(); ProfileStore.Save(_policy, _icons, _lines); Application.Current.Shutdown(); };
        _cursorTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _cursorTimer.Tick += (_, _) => Tick();
        FillMonitors();
        SyncRows();
        Status(_ocr.Available ? $"OCR の言語: {_ocr.Language}" : "OCR が使えません。Windows の設定で日本語の「光学式文字認識」を追加してください。");
    }

    private UIElement Build()
    {
        var top = new StackPanel { Margin = new Thickness(12) };
        StackPanel Line(params UIElement[] e) { var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) }; foreach (var x in e) p.Children.Add(x); return p; }
        TextBlock L(string t) => new() { Text = t, Width = 130, VerticalAlignment = VerticalAlignment.Center };
        top.Children.Add(Line(L("発表に使う画面"), _src));
        top.Children.Add(Line(L("視聴者に出す画面"), _dst));
        _start.Click += (_, _) => { if (_cts is null) Start(); else Stop(); };
        top.Children.Add(Line(_start, _pause));
        top.Children.Add(_status);
        _reh.Click += (_, _) => { _pipe.Rehearsal = _reh.IsChecked == true; _policy.ResetNumbers(); _pipe.Invalidate(); };
        _only.Click += (_, _) => CollectionViewSource.GetDefaultView(_rows).Refresh();
        top.Children.Add(Line(_reh, _only));
        var all = new Button { Content = "未定をまとめて「見せる」(メール・URL・長い英数字は除く)", Padding = new Thickness(10, 3, 10, 3) };
        all.Click += (_, _) =>
        {
            var target = _rows.Where(r => r.Decision == Decision.Undecided && !Policy.LooksSensitive(r.Text)).ToList();
            var msg = $"{target.Count} 件の文字を「見せる」にします。\n\n顧客名・人名・環境名が混ざっていないか、先に一覧を見て「帯で隠す」か「仮の名前」にしてください。\n\n続けますか?";
            if (target.Count == 0 || MessageBox.Show(this, msg, "確認", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            foreach (var r in target) r.Decision = Decision.Show;
            CollectionViewSource.GetDefaultView(_rows).Refresh();
        };
        var refresh = new Button { Content = "決めた行を一覧から片づける", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
        refresh.Click += (_, _) => CollectionViewSource.GetDefaultView(_rows).Refresh();
        top.Children.Add(Line(all, refresh));

        var view = CollectionViewSource.GetDefaultView(_rows);
        view.Filter = o => _only.IsChecked != true || ((Row)o).Decision == Decision.Undecided;
        var grid = new DataGrid { ItemsSource = view, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, Margin = new Thickness(12, 0, 12, 12) };
        var pic = new FrameworkElementFactory(typeof(Image));
        pic.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Picture)));
        pic.SetValue(FrameworkElement.MaxHeightProperty, 28.0);
        pic.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        grid.Columns.Add(new DataGridTemplateColumn { Header = "画面での見た目", Width = 180, CellTemplate = new DataTemplate { VisualTree = pic } });
        grid.Columns.Add(new DataGridTextColumn { Header = "画面に出てきた文字", Binding = new Binding(nameof(Row.Text)) { Mode = BindingMode.OneTime }, IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var combo = new FrameworkElementFactory(typeof(ComboBox));
        combo.SetValue(ItemsControl.ItemsSourceProperty, Row.Choices);
        combo.SetValue(ItemsControl.DisplayMemberPathProperty, "Value");
        combo.SetValue(System.Windows.Controls.Primitives.Selector.SelectedValuePathProperty, "Key");
        combo.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, new Binding(nameof(Row.Decision)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        grid.Columns.Add(new DataGridTemplateColumn { Header = "扱い", Width = 120, CellTemplate = new DataTemplate { VisualTree = combo } });
        var box = new FrameworkElementFactory(typeof(TextBox));
        box.SetBinding(TextBox.TextProperty, new Binding(nameof(Row.Alias)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        grid.Columns.Add(new DataGridTemplateColumn { Header = "仮の名前", Width = 140, CellTemplate = new DataTemplate { VisualTree = box } });

        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top); dock.Children.Add(grid);
        return dock;
    }

    private void FillMonitors()
    {
        var m = Native.Monitors();
        _src.ItemsSource = m;
        _src.SelectedItem = m.FirstOrDefault(x => x.Primary) ?? m.FirstOrDefault();
        var d = new List<object> { "ウィンドウで表示(OBS・ウィンドウ共有用)" };
        d.AddRange(m);
        _dst.ItemsSource = d;
        _dst.SelectedItem = (object?)m.FirstOrDefault(x => !x.Primary) ?? d[0];
    }

    private void SyncRows()
    {
        foreach (var e in _policy.Snapshot())
        {
            if (!_known.Add(TextKey.Of(e.Text))) continue;
            var r = new Row { Text = e.Text, Picture = Thumb(TextKey.Of(e.Text)), Alias = e.Alias, Decision = e.Decision };
            r.Changed += x => { _policy.Set(x.Text, x.Decision, x.Alias); _pipe.Invalidate(); };
            _rows.Insert(0, r);
        }
    }

    private System.Windows.Media.Imaging.BitmapSource? Thumb(string key)
    {
        if (!_pipe.Pictures.TryGetValue(key, out var f)) return null;
        var b = System.Windows.Media.Imaging.BitmapSource.Create(f.W, f.H, 96, 96, PixelFormats.Bgr32, null, f.Px, f.W * 4);
        b.Freeze();
        return b;
    }

    private void Start()
    {
        if (!_ocr.Available || _src.SelectedItem is not Monitor s) return;
        var t = _dst.SelectedItem as Monitor;
        if (t is not null && t.Handle == s.Handle) { Status("発表に使う画面と、視聴者に出す画面は別にしてください。"); return; }
        try { _source = new ScreenSource(s.Handle); }
        catch (Exception ex) { Status("取り込みを始められません: " + ex.Message); return; }
        _srcMon = s;
        _audience = new AudienceWindow(t);
        _audience.Closed += (_, _) => { if (_cts is not null) Stop(); };
        _audience.Show();
        _cts = new CancellationTokenSource();
        _start.Content = "停止";
        _src.IsEnabled = _dst.IsEnabled = false;
        _pipe.Invalidate();
        _cursorTimer.Start();
        var ct = _cts.Token; var src = _source;
        _ = Task.Run(() => Loop(src, ct));
    }

    private void Stop()
    {
        var c = _cts; _cts = null;
        c?.Cancel();
        _cursorTimer.Stop();
        _source?.Dispose(); _source = null;
        var a = _audience; _audience = null; a?.Close();
        _start.Content = "開始";
        _src.IsEnabled = _dst.IsEnabled = true;
        ProfileStore.Save(_policy, _icons, _lines);
    }

    private async Task Loop(ScreenSource src, CancellationToken ct)
    {
        Frame? last = null; long ticks = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (src.Closed) { await Blank("取り込み元の画面が見つかりません"); return; }
                var n = await src.NextAsync(150, ct);
                if (n is { } v) (last, ticks) = (v.Frame, v.Ticks);
                if (last is null) continue;
                var p = await _pipe.ProcessAsync(last);
                if (p is null) continue;
                double ms = n is null ? 0 : (Native.NowTicks() - ticks) / 10000.0;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested || _audience is null) return;
                    _audience.Show(p);
                    _ok = true;
                    if (ms > 0) { _lat.Enqueue(ms); if (_lat.Count > 60) _lat.Dequeue(); }
                    var o = _lat.OrderBy(x => x).ToArray();
                    Status($"表示の遅れ 中央値 {(o.Length > 0 ? o[o.Length / 2] : 0):0} ミリ秒 / 最大 {(o.Length > 0 ? o[^1] : 0):0} ミリ秒(直近 {o.Length} 回)\n文字の読み取り {_pipe.LastOcrMs:0} / 合成 {_pipe.LastComposeMs:0} ミリ秒   見せている文字 {p.Shown} 件・置き換え {p.Replaced} 件");
                });
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { await Blank("確認できないため、映像を止めています"); await Dispatcher.InvokeAsync(() => Status("エラー: " + ex.Message)); try { await Task.Delay(500, ct); } catch { return; } }
        }
    }

    private bool _ok;
    private async Task Blank(string why) => await Dispatcher.InvokeAsync(() => { _ok = false; _audience?.Blank(why); });

    private void Tick()
    {
        if (_audience is null || _srcMon is null) return;
        if (_audience.ScreenBounds.Intersects(_srcMon.Bounds)) { _audience.Blank("このウィンドウを、発表に使う画面とは別の画面へ移してください"); return; }
        if (_pause.IsChecked == true) { _audience.Blank(" "); return; }
        if (!_ok) return;
        _audience.Blank(null);
        _audience.MoveCursor(_srcMon.Bounds);
    }

    private void Status(string s) => _status.Text = s;
}
