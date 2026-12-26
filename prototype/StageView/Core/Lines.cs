using System;
using System.Collections.Generic;
using System.Linq;

namespace StageView.Core;

/// <summary>
/// 画面の「行」を、OCR に頼らず線そのものの並びから決める。OCR は1つの項目を1文字ずつに割ったり、丸ごと読み落としたりするが、
/// 行の範囲は画素だけで決まるので、同じ画面なら必ず同じ行になる。見せる・隠すはすべてこの行の単位で決める。
/// </summary>
public static class Lines
{
    private const int Cw = 4, Ch = 2, MaxH = 110;

    public static List<Box> Find(bool[] safe, byte[] under, int w, int h, List<Box>? ends = null)
    {
        int cw = (w + Cw - 1) / Cw, ch = (h + Ch - 1) / Ch;
        var on = new bool[cw * ch];
        // 縦に長く細い線(入力欄や枠の縦線)は文字ではないので、行のまとまりには入れない
        System.Threading.Tasks.Parallel.For(0, cw, cx =>
        {
            for (int x = cx * Cw; x < Math.Min(w, (cx + 1) * Cw); x++)
                for (int y = 0; y < h;)
                {
                    if (safe[y * w + x]) { y++; continue; }
                    int e = y;
                    while (e < h && !safe[e * w + x]) e++;
                    bool tall = e - y >= 26;
                    for (int q = y; q < e; q++)
                    {
                        if (tall)
                        {
                            int t = 1;
                            for (int k = x - 1; k >= 0 && t < 5 && !safe[q * w + k]; k--) t++;
                            for (int k = x + 1; k < w && t < 5 && !safe[q * w + k]; k++) t++;
                            if (t < 5) continue;
                        }
                        on[q / Ch * cw + cx] = true;
                    }
                    y = e;
                }
        });
        var parts = new List<Box>();
        var stack = new Stack<int>();
        for (int i = 0; i < on.Length; i++)
        {
            if (!on[i]) continue;
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = 0, y1 = 0;
            on[i] = false; stack.Push(i);
            while (stack.Count > 0)
            {
                int c = stack.Pop(), cx = c % cw, cy = c / cw;
                x0 = Math.Min(x0, cx); x1 = Math.Max(x1, cx); y0 = Math.Min(y0, cy); y1 = Math.Max(y1, cy);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int nx = cx + dx, ny = cy + dy;
                        if (nx < 0 || ny < 0 || nx >= cw || ny >= ch || !on[ny * cw + nx]) continue;
                        on[ny * cw + nx] = false; stack.Push(ny * cw + nx);
                    }
            }
            var b = new Box(x0 * Cw, y0 * Ch, (x1 - x0 + 1) * Cw, (y1 - y0 + 1) * Ch);
            if (IsFrameEnd(safe, under, w, h, b)) { ends?.Add(b.Inflate(1, 1).Clip(w, h)); continue; }
            if (b.H <= MaxH) parts.Add(b); // 写真や影などの大きなかたまりは文字の行ではない
        }
        // 横に並んだかたまりを、文字の高さ程度のすき間までつなぐ。変わらなくなるまで繰り返す
        for (bool again = true; again;)
        {
            again = false;
            parts.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            var res = new List<Box>();
            foreach (var p in parts)
            {
                int hit = -1;
                for (int i = res.Count - 1; i >= 0; i--)
                {
                    var r = res[i];
                    int ov = Math.Min(r.Bottom, p.Bottom) - Math.Max(r.Y, p.Y), mn = Math.Min(r.H, p.H), mx = Math.Max(r.H, p.H);
                    if (p.X - r.Right > Math.Max(8, mx * 9 / 10) || ov * 2 < mn) continue;
                    if (r.Union(p).H > Math.Max(mx * 3 / 2, 12)) continue;
                    if (Wall(under, w, h, r, p)) continue;
                    hit = i; break;
                }
                if (hit < 0) res.Add(p); else { res[hit] = res[hit].Union(p); again = true; }
            }
            parts = res;
        }
        return parts.Where(b => b.W >= 6 && b.H >= 6).Select(b => b.Clip(w, h)).ToList();
    }

    /// <summary>
    /// アドレス欄などの、丸い枠の端か。縦長の細い線で、上の端と下の端の両方から、同じ側へ長い横線が伸びているものだけ。
    /// </summary>
    private static bool IsFrameEnd(bool[] flat, byte[] under, int w, int h, Box b)
    {
        if (b.H < 20 || b.H > 90 || b.W * 10 > b.H * 8) return false;
        int n = 0;
        for (int y = b.Y; y < Math.Min(h, b.Bottom); y++) for (int x = b.X; x < Math.Min(w, b.Right); x++) if (!flat[y * w + x]) n++;
        if (n > (b.W + b.H) * 5) return false;
        bool LineAt(int y, bool right)
        {
            for (int yy = Math.Max(1, y - 5); yy <= Math.Min(h - 2, y + 5); yy++)
            {
                int hit = 0;
                for (int k = 6; k < 60; k += 6)
                {
                    int x = right ? b.Right + k : b.X - k;
                    if (x < 0 || x >= w) break;
                    int i = (yy * w + x) * 4;
                    if (Differ(under, i, i - w * 4)) hit++;
                }
                if (hit >= 8) return true;
            }
            return false;
        }
        return (LineAt(b.Y, true) && LineAt(b.Bottom, true)) || (LineAt(b.Y, false) && LineAt(b.Bottom, false));
    }

    private static bool Differ(byte[] p, int i, int j) => Math.Abs(p[i] - p[j]) + Math.Abs(p[i + 1] - p[j + 1]) + Math.Abs(p[i + 2] - p[j + 2]) > 15;

    /// <summary>2つのかたまりの間で背景の色が変わるか、枠線があるか。あれば別のボタン・別の窓なので、1つの行にしない。</summary>
    private static bool Wall(byte[] under, int w, int h, Box a, Box b)
    {
        int y0 = Math.Max(a.Y, b.Y), y1 = Math.Min(Math.Min(a.Bottom, b.Bottom), h);
        int x0 = Math.Max(0, Math.Min(a.Right, b.Right) - 2), x1 = Math.Min(w - 1, Math.Max(a.X, b.X) + 2);
        if (y1 <= y0) return false;
        foreach (int y in new[] { (y0 + y1) / 2, y0 + (y1 - y0) / 4 })
            for (int x = x0 + 1; x <= x1; x++)
            {
                int i = (y * w + x) * 4, j = i - 4;
                if (Math.Abs(under[i] - under[j]) + Math.Abs(under[i + 1] - under[j + 1]) + Math.Abs(under[i + 2] - under[j + 2]) > 15) return true;
            }
        return false;
    }

    /// <summary>OCR の単語を行に割り当てる。単語が1つもない行も、読めていない行として残す。</summary>
    public static List<Segment> Assign(IReadOnlyList<Segment> read, IReadOnlyList<Box> lines, Frame f)
    {
        var words = new List<Word>[lines.Count];
        var orphan = new List<Segment>();
        foreach (var s in read)
        {
            var left = new List<Word>();
            foreach (var q in s.Words)
            {
                int best = -1; long area = 0;
                for (int i = 0; i < lines.Count; i++)
                {
                    var b = lines[i];
                    long a = (long)Math.Max(0, Math.Min(b.Right, q.Box.Right) - Math.Max(b.X, q.Box.X)) * Math.Max(0, Math.Min(b.Bottom, q.Box.Bottom) - Math.Max(b.Y, q.Box.Y));
                    if (a > area) { area = a; best = i; }
                }
                if (best < 0) left.Add(q); else (words[best] ??= new()).Add(q);
            }
            if (left.Count > 0) orphan.Add(Make(left, null));
        }
        var res = new List<Segment>();
        for (int i = 0; i < lines.Count; i++)
        {
            var ws = words[i] ?? new();
            var rows = Rows(ws);
            if (rows.Count < 2) { res.Add(Make(ws, lines[i])); continue; }
            // 枠や影でつながって2行以上が1つになっていた。読めた単語の高さで分ける(左右は元の幅のまま調べ、読み落としを見逃さない)
            foreach (var r in rows)
            {
                int y0 = Math.Max(lines[i].Y, r.Min(q => q.Box.Y) - 2), y1 = Math.Min(lines[i].Bottom, r.Max(q => q.Box.Bottom) + 2);
                res.Add(Make(r, y1 > y0 ? new Box(lines[i].X, y0, lines[i].W, y1 - y0) : lines[i]));
            }
        }
        res.AddRange(orphan);
        return res.Select(s => s with { Hash = IconMemory.Hash(f, s.Line) }).ToList();
    }

    /// <summary>単語を、高さの重ならない行に分ける。</summary>
    private static List<List<Word>> Rows(List<Word> ws)
    {
        var rows = new List<List<Word>>();
        int bottom = int.MinValue;
        foreach (var q in ws.OrderBy(q => q.Box.Y))
        {
            if (rows.Count == 0 || q.Box.Y >= bottom) { rows.Add(new()); bottom = q.Box.Bottom; }
            rows[^1].Add(q); bottom = Math.Max(bottom, q.Box.Bottom);
        }
        return rows;
    }

    public static Segment Make(List<Word> ws, Box? line)
    {
        ws.Sort((a, b) => a.Box.X.CompareTo(b.Box.X));
        var box = ws.Count == 0 ? line!.Value : ws.Select(q => q.Box).Aggregate((p, q) => p.Union(q));
        return new Segment(string.Join(" ", ws.Select(q => q.Text)), box, ws) { Line = line ?? box };
    }

    /// <summary>行の中に、OCR が読んでいない「文字列らしい長さ」の線があるか。アイコン1つ分までは許す。</summary>
    public static bool HasUnreadText(Segment s, bool[] safe, int w)
    {
        if (s.Words.Count == 0) return true;
        int from = -1, last = -1, limit = Math.Max(12, s.Line.H * 3 / 2);
        for (int x = s.Line.X; x < s.Line.Right; x++)
        {
            bool read = false;
            foreach (var q in s.Words) if (x >= q.Box.X - 3 && x < q.Box.Right + 3) { read = true; break; }
            if (read) { from = -1; continue; }
            bool ink = false;
            for (int y = s.Line.Y; y < s.Line.Bottom && !ink; y++) ink = !safe[y * w + x];
            if (!ink) continue;
            if (from < 0) from = x;
            last = x;
            if (last - from + 1 > limit) return true;
        }
        return false;
    }

    /// <summary>1行だけを余白つきで拡大した画像。画面全体では読み落とした行も、これなら読めることが多い。</summary>
    public static (Frame Image, int Scale, int Pad) Enlarge(Frame f, Box b, int target)
    {
        int k = Math.Clamp(target / Math.Max(1, b.H), 1, 5), pad = 40, w = b.W * k + pad * 2, h = b.H * k + pad * 2;
        var (bg, _) = Composer.Colors(f, b);
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double sx = Math.Clamp((x - pad + 0.5) / k - 0.5, -1, b.W), sy = Math.Clamp((y - pad + 0.5) / k - 0.5, -1, b.H);
                int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy); double fx = sx - ix, fy = sy - iy;
                for (int c = 0; c < 3; c++)
                {
                    double P(int xx, int yy) => xx < 0 || yy < 0 || xx >= b.W || yy >= b.H ? (bg >> (c * 8)) & 255 : f.Px[((b.Y + yy) * f.W + b.X + xx) * 4 + c];
                    px[(y * w + x) * 4 + c] = (byte)(P(ix, iy) * (1 - fx) * (1 - fy) + P(ix + 1, iy) * fx * (1 - fy) + P(ix, iy + 1) * (1 - fx) * fy + P(ix + 1, iy + 1) * fx * fy);
                }
                px[(y * w + x) * 4 + 3] = 255;
            }
        return (new Frame(px, w, h), k, pad);
    }

    public static Frame Crop(Frame f, Box b)
    {
        var px = new byte[b.W * b.H * 4];
        for (int y = 0; y < b.H; y++) Buffer.BlockCopy(f.Px, ((b.Y + y) * f.W + b.X) * 4, px, y * b.W * 4, b.W * 4);
        return new Frame(px, b.W, b.H);
    }
}

/// <summary>
/// 行の「絵」と、最初にきちんと読めたときの文字の組。画素がまったく同じ行は、後で OCR の読み方が揺れても、
/// 読み落とされても、最初に読めた文字として扱う。見せてよいかはその文字の扱いで決まる(後から隠すに変えれば隠れる)。
/// </summary>
public sealed class LineMemory
{
    private const int Max = 50_000;
    private readonly object _gate = new();
    private readonly Dictionary<ulong, (string Text, bool Checked)> _text = new();

    /// <summary>Checked は、リハーサルで2回読んで確かめた行。</summary>
    public (string? Text, bool Checked) Find(ulong hash) { lock (_gate) return _text.TryGetValue(hash, out var v) ? v : (null, false); }
    public void Add(ulong hash, string text, bool check) { lock (_gate) if (_text.Count < Max && (!_text.TryGetValue(hash, out var v) || (check && !v.Checked))) _text[hash] = (text, check); }
    public Dictionary<ulong, string> Snapshot() { lock (_gate) return _text.Where(t => t.Value.Checked).ToDictionary(t => t.Key, t => t.Value.Text); }
}
