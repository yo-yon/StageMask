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
        new(Decision.Undecided, "自動"), new(Decision.Show, "見せる"), new(Decision.Alias, "仮の名前"), new(Decision.Hide, "帯で隠す"),
    };
    private Decision _d; private string _alias = "";
    public string Text { get; init; } = "";
    public string Key { get; init; } = "";
    public int Group { get; set; }
    private string _result = "";
    /// <summary>今の設定で、視聴者にどう見えるか。</summary>
    public string Result { get => _result; set { if (_result == value) return; _result = value; PropertyChanged?.Invoke(this, new(nameof(Result))); } }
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
    private readonly Button _rehearse = new() { Content = "リハーサル", Padding = new Thickness(16, 4, 16, 4) };
    private readonly Button _live = new() { Content = "本番を始める", Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _stop = new() { Content = "停止", Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly CheckBox _pause = new() { Content = "真っ黒にする (Ctrl+Alt+B)", VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _freeze = new() { Content = "今の画面で止める (Ctrl+Alt+F)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly CheckBox _strict = new() { Content = "厳しいモード: 自分で「見せる」にした文字だけを出す", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _memo = new() { AcceptsReturn = true, Height = 96, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Yu Gothic UI") };
    private readonly TextBlock _memoNote = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, Margin = new Thickness(0, 2, 0, 6) };
    private readonly ComboBox _filter = new() { ItemsSource = new[] { "すべて", "見せる文字", "隠す文字" }, SelectedIndex = 0, Width = 120 };
    private readonly DispatcherTimer _memoTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private DataGrid _grid = new();
    private bool _isLive;
    private Task _loop = Task.CompletedTask;
    public Task LoopTask => _loop;
    public Policy Policy => _policy;
    public string StatusText => _status.Text;
    public string MemoText { set => _memo.Text = value; }
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private readonly DispatcherTimer _cursorTimer;
    private ScreenSource? _source;
    private AudienceWindow? _audience;
    private CancellationTokenSource? _cts;
    private Monitor? _srcMon;
    private readonly Queue<double> _lat = new();

    public ControlWindow()
    {
        (_policy, _icons, _lines, var loadError) = ProfileStore.Load();
        _pipe = new Pipeline(_ocr.ReadAsync, _policy, _icons, _lines) { Rehearsal = true };
        _pipe.NewText += () => Dispatcher.BeginInvoke(SyncRows);
        Title = "StageView 試作版"; Width = 760; Height = 860;
        _memo.Text = _policy.Memo.Source; _strict.IsChecked = _policy.Strict;
        Content = Build();
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE);
            HwndSource.FromHwnd(h)?.AddHook(OnMessage);
            // 0x4003 = Ctrl + Alt、押しっぱなしの繰り返しは無視
            bool ok = Native.RegisterHotKey(h, 1, 0x4003, 'B') & Native.RegisterHotKey(h, 2, 0x4003, 'F');
            if (!ok) Status("Ctrl+Alt+B / F を他のアプリが使っているため、キー操作の一部が効きません。画面のチェックボックスは使えます。");
        };
        Closed += (_, _) => { ApplyMemo(); Stop(); Application.Current.Shutdown(); };
        _cursorTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _cursorTimer.Tick += (_, _) => Tick();
        FillMonitors();
        SyncRows();
        ShowMemoNote();
        if (loadError is not null) Status("前回の設定とメモを読めませんでした。メモは空の状態です。書き直してから使ってください。(" + loadError + ")");
        else Status(_ocr.Available ? $"OCR の言語: {_ocr.Language}" : "OCR が使えません。Windows の設定で日本語の「光学式文字認識」を追加してください。");
    }

    private UIElement Build()
    {
        var top = new StackPanel { Margin = new Thickness(12) };
        StackPanel Line(params UIElement[] e) { var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) }; foreach (var x in e) p.Children.Add(x); return p; }
        TextBlock L(string t) => new() { Text = t, Width = 130, VerticalAlignment = VerticalAlignment.Center };
        top.Children.Add(Line(L("発表に使う画面"), _src));
        top.Children.Add(Line(L("視聴者に出す画面"), _dst));
        _rehearse.Click += async (_, _) => { await _loop; Start(false); };
        // 裏の処理が終わってから確認に進む(確認の後で「リハーサルで見た文字」が増えないように)
        _live.Click += async (_, _) => { _live.IsEnabled = false; await _loop; _live.IsEnabled = true; SyncRows(); if (Confirm()) Start(true); };
        _stop.Click += (_, _) => Stop();
        top.Children.Add(Line(_rehearse, _live, _stop));
        _freeze.Click += (_, _) => FreezeChanged();
        _pause.Click += (_, _) => Tick();
        top.Children.Add(Line(_pause, _freeze));
        top.Children.Add(_status);
        top.Children.Add(new TextBlock { Text = "映してはいけない言葉のメモ(1行に1つ。「サンプル商事 = A社」と書くと、代わりに出す名前も決められる)", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
        top.Children.Add(_memo);
        top.Children.Add(_memoNote);
        _memo.TextChanged += (_, _) => { _memoTimer.Stop(); _memoTimer.Start(); };
        _memo.LostFocus += (_, _) => ApplyMemo();
        _memoTimer.Tick += (_, _) => ApplyMemo();
        _strict.Click += (_, _) => { _policy.Strict = _strict.IsChecked == true; Changed(); };
        top.Children.Add(Line(_strict));
        var group = new Button { Content = "選んだ行と同じ一覧を、全部「見せる」", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
        group.Click += (_, _) => ShowGroup(true);
        var all = new Button { Content = "表示中の「自動」を全部「見せる」", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
        all.Click += (_, _) =>
        {
            // メール・URL・一覧の中身・読めない文字は対象にしない(1つずつ選べば見せられる)
            var kinds = _policy.Snapshot().ToDictionary(e => TextKey.Of(e.Text), e => e.Kind);
            var target = CollectionViewSource.GetDefaultView(_rows).Cast<Row>().Where(r => r.Decision == Decision.Undecided && kinds.GetValueOrDefault(r.Key) == Kind.Normal).ToList();
            var msg = $"{target.Count} 件の文字を「見せる」にします。\n\n顧客名・人名・環境名が混ざっていないか、先に一覧を見てください。\n\n続けますか?";
            if (target.Count == 0 || MessageBox.Show(this, msg, "確認", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            foreach (var r in target) r.Decision = Decision.Show;
        };
        _filter.SelectionChanged += (_, _) => CollectionViewSource.GetDefaultView(_rows).Refresh();
        top.Children.Add(Line(_filter, group, all));

        var view = CollectionViewSource.GetDefaultView(_rows);
        view.Filter = o => _filter.SelectedIndex switch { 1 => _policy.Shows(((Row)o).Key), 2 => !_policy.Shows(((Row)o).Key), _ => true };
        var grid = new DataGrid { ItemsSource = view, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, Margin = new Thickness(12, 0, 12, 12) };
        _grid = grid;
        var pic = new FrameworkElementFactory(typeof(Image));
        pic.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Picture)));
        pic.SetValue(FrameworkElement.MaxHeightProperty, 28.0);
        pic.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        grid.Columns.Add(new DataGridTemplateColumn { Header = "画面での見た目", Width = 150, CellTemplate = new DataTemplate { VisualTree = pic } });
        grid.Columns.Add(new DataGridTextColumn { Header = "画面に出てきた文字", Binding = new Binding(nameof(Row.Text)) { Mode = BindingMode.OneTime }, IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var combo = new FrameworkElementFactory(typeof(ComboBox));
        combo.SetValue(ItemsControl.ItemsSourceProperty, Row.Choices);
        combo.SetValue(ItemsControl.DisplayMemberPathProperty, "Value");
        combo.SetValue(System.Windows.Controls.Primitives.Selector.SelectedValuePathProperty, "Key");
        combo.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, new Binding(nameof(Row.Decision)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        grid.Columns.Add(new DataGridTemplateColumn { Header = "扱い", Width = 95, CellTemplate = new DataTemplate { VisualTree = combo } });
        var box = new FrameworkElementFactory(typeof(TextBox));
        box.SetBinding(TextBox.TextProperty, new Binding(nameof(Row.Alias)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        grid.Columns.Add(new DataGridTemplateColumn { Header = "仮の名前", Width = 110, CellTemplate = new DataTemplate { VisualTree = box } });
        grid.Columns.Add(new DataGridTextColumn { Header = "視聴者には", Binding = new Binding(nameof(Row.Result)), IsReadOnly = true, Width = 170 });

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
        // 本番中に初めて出た文字も一覧に載るが、自動では見せない
        foreach (var e in _policy.Snapshot())
        {
            var key = TextKey.Of(e.Text);
            if (!_known.Add(key)) continue;
            var r = new Row { Text = e.Text, Key = key, Group = e.Group, Picture = Thumb(key), Alias = e.Alias, Decision = e.Decision };
            r.Changed += x => { _policy.Set(x.Text, x.Decision, x.Alias); Changed(); };
            _rows.Insert(0, r);
        }
        foreach (var r in _rows) r.Result = _policy.Explain(r.Key);
    }

    private void Changed()
    {
        foreach (var r in _rows) r.Result = _policy.Explain(r.Key);
        _pipe.Invalidate();
    }

    public void ApplyMemo()
    {
        _memoTimer.Stop();
        if (_memo.Text == _policy.Memo.Source) return;
        _policy.Memo = new Memo(_memo.Text);
        ShowMemoNote();
        Changed();
        SaveNow();
    }

    private void ShowMemoNote()
    {
        var m = _policy.Memo; var notes = new List<string>();
        var sh = m.ShortWords.ToList(); var un = m.Unusable.ToList();
        if (sh.Count > 0) notes.Add($"短い言葉({string.Join("、", sh)})は、それを含む関係のない文字も隠します。");
        if (un.Count > 0) notes.Add($"この行は探せません: {string.Join(" / ", un)}");
        _memoNote.Text = string.Join("\n", notes);
        _memoNote.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveNow() { if (ProfileStore.Save(_policy, _icons, _lines) is { } err) Status("設定とメモを保存できませんでした: " + err); }

    public void ShowGroup(bool ask)
    {
        if (_grid.SelectedItem is not Row { Group: > 0 } sel) { Status("一覧の中の行(「隠す(一覧の中)」と出ている行)を1つ選んでから押してください。"); return; }
        var target = _rows.Where(r => r.Group == sel.Group && r.Decision == Decision.Undecided && _policy.MemoHit(r.Key) is null).ToList();
        if (ask && MessageBox.Show(this, $"この一覧の {target.Count} 件を「見せる」にします。メール・URL の行も含みます。続けますか?", "確認", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        foreach (var r in target) r.Decision = Decision.Show;
    }

    /// <summary>そのまま見せる文字を、本番の前に必ず確かめてもらう。</summary>
    public ConfirmWindow BuildConfirm()
    {
        ApplyMemo();
        var shown = _policy.Snapshot().Where(e => _policy.Shows(TextKey.Of(e.Text)))
            .Select(e => (e.Text, Warn(e), Thumb(TextKey.Of(e.Text)))).ToList();
        string? Warn(Entry e)
        {
            var near = e.Readings.Append(e.Text).Select(t => _policy.Memo.Near(t)?.Word).FirstOrDefault(x => x is not null);
            if (near is not null) return $"メモの「{near}」に似ています";
            // 似た字をそろえても食い違うものだけ知らせる(ー と 一 の違いなどは、知らせても役に立たない)
            var other = e.Readings.FirstOrDefault(t => Memo.Fold(t) != Memo.Fold(e.Text));
            return other is null ? null : $"別の読み方:「{other}」";
        }
        return new ConfirmWindow(shown, _policy.Memo.Terms.Count == 0);
    }

    private bool Confirm()
    {
        var w = BuildConfirm();
        w.Owner = this;
        if (w.ShowDialog() != true) return false;
        ApplyConfirm(w);
        return true;
    }

    public void ApplyConfirm(ConfirmWindow w)
    {
        foreach (var t in w.ToHide.ToList()) { var k = TextKey.Of(t); if (_rows.FirstOrDefault(r => r.Key == k) is { } row) row.Decision = Decision.Hide; else _policy.Set(t, Decision.Hide); }
        Changed();
    }

    private IntPtr OnMessage(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != 0x0312) return IntPtr.Zero; // WM_HOTKEY
        if (w == (IntPtr)1) { _pause.IsChecked = _pause.IsChecked != true; Tick(); }
        if (w == (IntPtr)2) { _freeze.IsChecked = _freeze.IsChecked != true; FreezeChanged(); }
        handled = true;
        return IntPtr.Zero;
    }

    /// <summary>止めている間も裏では読み続け、解除したら最新の画面を作り直してから出す。</summary>
    private void FreezeChanged()
    {
        if (_freeze.IsChecked != true) _pipe.Invalidate();
        Status(_freeze.IsChecked == true ? "視聴者の画面を止めています。準備ができたら解除してください。" : "解除しました。");
    }

    private System.Windows.Media.Imaging.BitmapSource? Thumb(string key)
    {
        if (!_pipe.Pictures.TryGetValue(key, out var f)) return null;
        var b = System.Windows.Media.Imaging.BitmapSource.Create(f.W, f.H, 96, 96, PixelFormats.Bgr32, null, f.Px, f.W * 4);
        b.Freeze();
        return b;
    }

    /// <param name="live">true は本番(初めて見る文字は隠す)。false はリハーサルで、見本の窓は画面共有に映らない。</param>
    public void Start(bool live)
    {
        if (!_ocr.Available || _src.SelectedItem is not Monitor s || _cts is not null || !_loop.IsCompleted) return;
        var t = live ? _dst.SelectedItem as Monitor : null;
        if (t is not null && t.Handle == s.Handle) { Status("発表に使う画面と、視聴者に出す画面は別にしてください。"); return; }
        try { _source = new ScreenSource(s.Handle); }
        catch (Exception ex) { Status("取り込みを始められません: " + ex.Message); return; }
        _srcMon = s;
        _isLive = live; _ok = false;
        _pipe.Rehearsal = !live;
        _policy.ResetNumbers();
        _freeze.IsChecked = false;
        _audience = new AudienceWindow(t, !live);
        _audience.Closed += (_, _) => { if (_cts is not null) Stop(); };
        _audience.Show();
        _cts = new CancellationTokenSource();
        _stop.IsEnabled = true; _rehearse.IsEnabled = _live.IsEnabled = false;
        _src.IsEnabled = _dst.IsEnabled = false;
        _pipe.Invalidate();
        _cursorTimer.Start();
        var ct = _cts.Token; var src = _source;
        _loop = Task.Run(() => Loop(src, ct));
    }

    public void Stop()
    {
        if (_cts is null) { SaveNow(); return; }
        var c = _cts; _cts = null;
        c?.Cancel();
        _cursorTimer.Stop();
        _source?.Dispose(); _source = null;
        var a = _audience; _audience = null; a?.Close();
        _stop.IsEnabled = false; _rehearse.IsEnabled = _live.IsEnabled = true;
        _src.IsEnabled = _dst.IsEnabled = true;
        SaveNow();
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
                    if (_freeze.IsChecked == true) return;
                    _audience.Show(p); _shownCount++;
                    _ok = true;
                    if (ms > 0) { _lat.Enqueue(ms); if (_lat.Count > 60) _lat.Dequeue(); }
                    var o = _lat.OrderBy(x => x).ToArray();
                    Status($"{(_isLive ? "本番中" : "リハーサル中")}   表示の遅れ 中央値 {(o.Length > 0 ? o[o.Length / 2] : 0):0} ミリ秒 / 最大 {(o.Length > 0 ? o[^1] : 0):0} ミリ秒(直近 {o.Length} 回)\n文字の読み取り {_pipe.LastOcrMs:0} / 合成 {_pipe.LastComposeMs:0} ミリ秒   見せている文字 {p.Shown} 件・置き換え {p.Replaced} 件");
                });
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { await Blank("確認できないため、映像を止めています"); await Dispatcher.InvokeAsync(() => Status("エラー: " + ex.Message)); try { await Task.Delay(500, ct); } catch { return; } }
        }
    }

    private bool _ok;
    private int _shownCount;
    public int ShownCount => _shownCount;
    private async Task Blank(string why) => await Dispatcher.InvokeAsync(() => { _ok = false; _audience?.Blank(why); });

    private void Tick()
    {
        if (_audience is null || _srcMon is null) return;
        if (_isLive && _audience.ScreenBounds.Intersects(_srcMon.Bounds)) { _audience.Blank("このウィンドウを、発表に使う画面とは別の画面へ移してください"); return; }
        if (_pause.IsChecked == true) { _audience.Blank(" "); return; }
        if (!_ok || (_freeze.IsChecked == true && _shownCount == 0)) return;
        _audience.Blank(null);
        if (_freeze.IsChecked == true) return;
        _audience.MoveCursor(_srcMon.Bounds);
    }

    private void Status(string s) => _status.Text = s;
}
