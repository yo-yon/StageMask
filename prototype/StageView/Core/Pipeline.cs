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
        var safe = Composer.SafeMask(f);
        _segs = segs = Core.Lines.Merge(segs, safe, f.W, f.H);
        bool added = false;
        foreach (var s in segs) added |= Policy.Note(s.Text);
        _last = Composer.Compose(f, safe, segs, Policy, Icons, Lines, Rehearsal);
        LastComposeMs = sw.Elapsed.TotalMilliseconds;
        _prev = f;
        if (added) NewText?.Invoke();
        return _last;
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
