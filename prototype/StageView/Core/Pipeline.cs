using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace StageView.Core;

/// <summary>画像の一部(横長の帯)を読み、元の画像の座標で行ごとの単語を返す。失敗したら例外を投げる。</summary>
public delegate Task<List<IReadOnlyList<Word>>> OcrFunc(Frame frame, Box strip);

/// <summary>
/// 取り込み → OCR → 合成 → 公開 を、必ず同じ1枚の画像について順番に行う。
/// OCR が終わっていない画像は決して外に出さない(出口がこのメソッドの戻り値しかない)。
/// </summary>
public sealed class Pipeline
{
    private const int Tile = 16;
    private readonly OcrFunc _ocr;
    private Frame? _prev;
    private List<Segment> _raw = new();
    private List<Segment> _segs = new();
    private Published? _last;
    private bool _dirtyPolicy = true;

    public Policy Policy { get; }
    public IconMemory Icons { get; }
    public LineMemory Lines { get; }
    public bool Rehearsal { get; set; }
    public double LastOcrMs { get; private set; }
    public double LastComposeMs { get; private set; }
    public IReadOnlyList<Segment> Segments => _segs;
    public event Action? NewText;
    /// <summary>リハーサルで見つけた行の絵(一覧で確かめるため)。保存はしない。</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, Frame> Pictures { get; } = new();

    public Pipeline(OcrFunc ocr, Policy policy, IconMemory icons, LineMemory lines) { _ocr = ocr; Policy = policy; Icons = icons; Lines = lines; }

    /// <summary>見せる・隠すの設定が変わったので、次の1枚を作り直す。</summary>
    public void Invalidate() => _dirtyPolicy = true;

    /// <returns>新しく公開する1枚。前回から変化がなければ null。</returns>
    public async Task<Published?> ProcessAsync(Frame f)
    {
        bool sized = _prev is not null && _prev.W == f.W && _prev.H == f.H;
        var strips = sized ? ChangedStrips(_prev!, f, _raw) : new List<Box> { new(0, 0, f.W, f.H) };
        bool policy = _dirtyPolicy;
        if (strips.Count == 0 && !policy) return null;
        _dirtyPolicy = false;

        var sw = Stopwatch.StartNew();
        // 下絵づくりは OCR の結果を使わないので、同じ1枚に対して並行して進める
        var masks = Task.Run(() => { var sf = Surface.SafeMask(f); var un = Surface.Fill(f, sf); return (sf, un, Composer.StrokeMask(Composer.FlatMask(f, sf, un), un, f.W, f.H)); });
        var segs = sized ? _raw.Where(s => !strips.Any(b => b.Intersects(s.Box))).ToList() : new List<Segment>();
        try
        {
            foreach (var b in strips)
                foreach (var line in await _ocr(f, b)) segs.AddRange(Segmenter.Split(line));
        }
        catch
        {
            _prev = null; // 読めなかった画像を「確認済み」として残さない
            _dirtyPolicy = true;
            throw;
        }
        LastOcrMs = sw.Elapsed.TotalMilliseconds;
        _raw = segs;
        sw.Restart();
        var (safe, under, flat) = await masks;
        var before = sized ? _segs.Where(s => !s.Unread).ToList() : new List<Segment>();
        var ends = new List<Box>();
        segs = await Resolve(f, under, flat, segs, ends);
        _segs = segs = MarkSplit(segs, Policy.Memo);
        bool added = false;
        if (Rehearsal) foreach (var g in Core.Lists.Opened(segs.Where(s => !s.Unread).ToList(), before, Policy)) Policy.NoteList(g);
        foreach (var s in segs) if (!s.Unread) added |= Policy.Note(s.Text, Rehearsal);
        _last = Composer.Compose(f, safe, under, flat, ends, segs, Policy, Icons, Rehearsal);
        LastComposeMs = sw.Elapsed.TotalMilliseconds;
        _prev = f;
        if (added) NewText?.Invoke();
        return _last;
    }

    /// <summary>メモの言葉が行の途中で折り返されたり、すき間で2つに分かれたりしていないか。つないで初めて見つかるものは両方隠す。</summary>
    public static List<Segment> MarkSplit(List<Segment> segs, Memo memo)
    {
        if (memo.Terms.Count == 0) return segs;
        var hit = new bool[segs.Count];
        for (int i = 0; i < segs.Count; i++)
        {
            if (segs[i].Unread) continue;
            Box a = segs[i].Box;
            for (int j = 0; j < segs.Count; j++)
            {
                if (i == j || segs[j].Unread) continue;
                Box b = segs[j].Box;
                int h = Math.Max(a.H, b.H);
                bool below = b.Y >= a.Bottom - h / 4 && b.Y - a.Bottom <= h && Math.Abs(a.X - b.X) <= h * 2;
                bool right = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y) > h / 2 && b.X >= a.Right - 4 && b.X - a.Right <= h * 2;
                if (!below && !right) continue;
                if (memo.Match(segs[i].Text) is null && memo.Match(segs[j].Text) is null && memo.Match(segs[i].Text + segs[j].Text) is not null) hit[i] = hit[j] = true;
            }
        }
        return segs.Select((s, i) => hit[i] ? s with { SplitHit = true } : s).ToList();
    }

    /// <summary>行ごとに文字を決める。前に見た絵ならその時の文字を使い、リハーサル中に読めなかった行は切り出して読み直す。</summary>
    private async Task<List<Segment>> Resolve(Frame f, byte[] under, bool[] flat, List<Segment> read, List<Box> ends)
    {
        var res = new List<Segment>();
        foreach (var s0 in Core.Lines.Assign(read, Core.Lines.Find(flat, under, f.W, f.H, ends), f))
        {
            var s = s0;
            var (text, done) = Lines.Find(s.Hash);
            if (text is null || (Rehearsal && !done))
            {
                bool wide = !IconMemory.IconShaped(flat, f.W, s.Line); // 正方形に近いものはアイコンとして扱う
                var good = Core.Lines.HasUnreadText(s, flat, f.W) ? null : s;
                if (Rehearsal && s.Line.H >= 8 && s.Line.H <= 120 && (wide || good is not null))
                {
                    // 同じ行を大きさを変えて読み直す。読み違いでメモをすり抜けるのを防ぐため、2通りの読み方をそろえて照合する
                    var readings = new List<Segment>();
                    if (good is not null) readings.Add(good);
                    foreach (int target in new[] { 56, 40, 84 })
                    {
                        if (readings.Count >= 2) break;
                        if (await ReadLine(f, s, target) is { } a && !Core.Lines.HasUnreadText(a, flat, f.W)) readings.Add(a);
                    }
                    good = readings.FirstOrDefault();
                    text = good?.Text ?? (wide ? TextKey.Picture(s.Hash) : null);
                    if (text is not null) foreach (var a in readings.Skip(1)) Policy.AddReading(text, a.Text);
                    if (good is not null) s = good;
                }
                else if (text is null) text = good?.Text;
                if (text is not null) Lines.Add(s.Hash, text, Rehearsal);
            }
            if (text is not null)
            {
                s = new Segment(text, s.Words.Count == 0 ? s.Line : s.Box, s.Words) { Line = s.Line, Hash = s.Hash, Known = true };
                if (Rehearsal && s.Line.W * s.Line.H < 400_000) Pictures.TryAdd(s.Key, Core.Lines.Crop(f, s.Line));
            }
            res.Add(s);
        }
        return res;
    }

    private async Task<Segment?> ReadLine(Frame f, Segment s, int target)
    {
        var (img, k, pad) = Core.Lines.Enlarge(f, s.Line, target);
        var ws = (await _ocr(img, new Box(0, 0, img.W, img.H))).SelectMany(l => l)
            .Select(q => new Word(q.Text, new Box(s.Line.X + (q.Box.X - pad) / k, s.Line.Y + (q.Box.Y - pad) / k, Math.Max(1, q.Box.W / k), Math.Max(1, q.Box.H / k)))).ToList();
        return ws.Count == 0 ? null : Core.Lines.Make(ws, s.Line) with { Hash = s.Hash };
    }

    /// <summary>前の1枚から変わった行のまとまり。文字が帯の境目で切れないように、前にあった文字の高さまで広げる。</summary>
    public static List<Box> ChangedStrips(Frame a, Frame b, IReadOnlyList<Segment> known)
    {
        int w = b.W, h = b.H, rows = (h + Tile - 1) / Tile;
        var dirty = new bool[rows];
        Parallel.For(0, rows, r =>
        {
            int from = r * Tile * w * 4, to = Math.Min(h, (r + 1) * Tile) * w * 4;
            dirty[r] = !a.Px.AsSpan(from, to - from).SequenceEqual(b.Px.AsSpan(from, to - from));
        });
        var list = new List<Box>();
        for (int r = 0; r < rows; r++)
        {
            if (!dirty[r]) continue;
            int s = r;
            while (r + 1 < rows && (dirty[r + 1] || (r + 2 < rows && dirty[r + 2]) || (r + 3 < rows && dirty[r + 3]))) r++;
            int y0 = Math.Max(0, s * Tile - 24), y1 = Math.Min(h, (r + 1) * Tile + 24);
            for (bool grown = true; grown;)
            {
                grown = false;
                foreach (var g in known)
                    if (g.Box.Y < y1 && g.Box.Bottom > y0 && (g.Box.Y < y0 || g.Box.Bottom > y1))
                    { y0 = Math.Max(0, Math.Min(y0, g.Box.Y - 6)); y1 = Math.Min(h, Math.Max(y1, g.Box.Bottom + 6)); grown = g.Box.Y < y0 || g.Box.Bottom > y1; }
            }
            if (list.Count > 0 && y0 <= list[^1].Bottom) { var p = list[^1]; list[^1] = new Box(0, p.Y, w, Math.Max(p.Bottom, y1) - p.Y); }
            else list.Add(new Box(0, y0, w, y1 - y0));
        }
        return list;
    }
}
