using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace StageView.Core;

/// <summary>仮の名前を書く場所と色(文字を書くのは表示側)。</summary>
public readonly record struct Caption(Box Box, string Text, uint Fg);

public sealed record Published(Frame Frame, IReadOnlyList<Caption> Captions, int Shown, int Replaced);

/// <summary>
/// 取り込んだ1枚と、その同じ1枚を OCR した結果から、相手に見せる1枚を作る。
///
/// 考え方: 元の画像から「隠す所を消す」のではなく、文字の線を全部消した下絵に「確認できた所だけを戻す」。
/// そのため、OCR が読み落とした文字も、読み違えた文字も、下絵の段階で消えたままになる。
///
/// 1. 下絵: 同じ色が縦か横に長く(MinRun 以上)続く画素だけを残す。背景・枠線・塗りは残り、文字の線は短いので残らない。
///    残らなかった画素は、すぐ左(なければ右)の残った画素の色で埋める。写真のように埋められない所は大きな色の板にする。
/// 2. 覚えた小さな絵(アイコン)だけを戻す。
/// 3. 「見せる」と決めた文字だけを戻す。
/// 4. それ以外の文字の場所は塗りつぶし、帯か仮の名前にする。
/// </summary>
public static class Composer
{
    public const int MinRun = 72;
    private const int Block = 64;

    public static Published Compose(Frame src, bool[] safe, byte[] baseImg, bool[] flat, IReadOnlyList<Segment> segs, Policy policy, IconMemory icons, bool learn)
    {
        int w = src.W, h = src.H;
        baseImg = (byte[])baseImg.Clone();
        RestoreFrames(src, safe, flat, baseImg, segs);

        var shown = new List<Segment>();
        var hidden = new List<Segment>();
        foreach (var s in segs)
        {
            if (s.Unread) continue; // 下絵の段階で消えている
            if (s.Known && policy.DecisionOf(s.Key) == Decision.Show) { shown.Add(s); Copy(src, baseImg, s.Line); }
            else if (policy.IsShown(s) && !HasUnreadGap(s, safe, w, h)) { shown.Add(s); Copy(src, baseImg, s.Box.Inflate(2, 2).Clip(w, h)); }
            else hidden.Add(s);
        }

        foreach (var c in IconMemory.Find(flat, w, h))
        {
            if (segs.Any(s => !s.Unread && s.Line.Intersects(c))) continue; // 文字として読めたものは絵として扱わない
            var hash = IconMemory.Hash(src, c);
            if (learn) icons.Add(hash);
            if (icons.Contains(hash)) Copy(src, baseImg, c);
        }

        var caps = new List<Caption>();
        var rows = segs.Where(s => !s.Unread).ToList();
        // 一覧の中は、名前の種類(サイト・帯など)を混ぜず「項目 N」にそろえる
        var label = Lists.Find(rows).ToDictionary(r => r.Row, r => r.Label);
        foreach (var (row, _) in Lists.Find(rows)) if (hidden.Contains(row)) policy.NumberItem(row);
        foreach (var s in hidden)
        {
            var b = s.Box.Inflate(3, 3).Clip(w, h);
            if (b.W < 2 || b.H < 2) continue;
            var (bg, fg) = Colors(src, b);
            Fill(baseImg, b, bg, w);
            var alias = policy.Substitute(s);
            if (alias is not null) caps.Add(new Caption(label.TryGetValue(s, out var lb) ? lb.Inflate(3, 3).Clip(w, h) : b, alias, fg));
            else
            {
                int bh = Math.Max(4, s.Box.H * 45 / 100);
                Fill(baseImg, new Box(s.Box.X, s.Box.Y + (s.Box.H - bh) / 2, s.Box.W, bh).Clip(w, h), Mix(bg, fg, 28), w);
            }
        }
        return new Published(new Frame(baseImg, w, h), caps, shown.Count, hidden.Count);
    }

    /// <summary>単語の間の広いすき間に、OCR が読んでいない線があるか。あれば「読み落としがある」とみなして見せない。</summary>
    private static bool HasUnreadGap(Segment s, bool[] safe, int w, int h)
    {
        for (int i = 1; i < s.Words.Count; i++)
        {
            int x0 = s.Words[i - 1].Box.Right, x1 = s.Words[i].Box.X;
            if (x1 - x0 < s.Box.H * 0.6) continue;
            int n = 0;
            for (int y = Math.Max(0, s.Box.Y); y < Math.Min(h, s.Box.Bottom); y++)
                for (int x = Math.Max(0, x0 + 2); x < Math.Min(w, x1 - 2); x++) if (!safe[y * w + x]) n++;
            if (n > s.Box.H / 2) return true;
        }
        return false;
    }

    /// <summary>同じ色(ごくわずかな差は許す)が、縦か横に MinRun 画素以上続く所を true にする。</summary>
    public static bool[] SafeMask(Frame f)
    {
        int w = f.W, h = f.H;
        var p = f.Px;
        var hor = new bool[w * h];
        var ver = new bool[w * h];
        Parallel.For(0, h, y =>
        {
            int st = 0, o = y * w * 4;
            for (int x = 1; x <= w; x++)
                if (x == w || !Near(p, o + x * 4, o + st * 4))
                {
                    if (x - st >= MinRun) Array.Fill(hor, true, y * w + st, x - st);
                    st = x;
                }
        });
        // 縦は、列を何本かまとめて上から見ていく(1列ずつだとメモリの読み方が悪く、遅いため)
        int strips = (w + 63) / 64;
        Parallel.For(0, strips, k =>
        {
            int xa = k * 64, xb = Math.Min(w, xa + 64);
            Span<int> st = stackalloc int[64];
            for (int y = 1; y <= h; y++)
                for (int x = xa; x < xb; x++)
                {
                    int s0 = st[x - xa];
                    if (y == h || !Near(p, (y * w + x) * 4, (s0 * w + x) * 4))
                    {
                        if (y - s0 >= MinRun) for (int q = s0; q < y; q++) ver[q * w + x] = true;
                        st[x - xa] = y;
                    }
                }
        });
        for (int i = 0; i < hor.Length; i++) hor[i] |= ver[i];
        return hor;
    }

    private static bool Near(byte[] p, int a, int b)
        => Math.Abs(p[a] - p[b]) <= 3 && Math.Abs(p[a + 1] - p[b + 1]) <= 3 && Math.Abs(p[a + 2] - p[b + 2]) <= 3;

    /// <summary>下絵と色がほとんど同じ所を true にする(背景・影など)。false の所が、文字やアイコンの線。行とアイコンの場所を探すのに使う。</summary>
    public static bool[] FlatMask(Frame f, bool[] safe, byte[] under)
    {
        var p = f.Px; var r = new bool[safe.Length];
        Parallel.For(0, f.H, y =>
        {
            for (int i = y * f.W; i < (y + 1) * f.W; i++)
                r[i] = safe[i] || Math.Abs(p[i * 4] - under[i * 4]) + Math.Abs(p[i * 4 + 1] - under[i * 4 + 1]) + Math.Abs(p[i * 4 + 2] - under[i * 4 + 2]) < 24;
        });
        return r;
    }

    /// <summary>
    /// 入力欄などの短い縦の枠線を戻す。文字の縦棒と間違えないよう、上下の端が同じ色の長い横線につながり、
    /// そばに同じくらい背の高い文字の行がないものだけにする。
    /// </summary>
    private static void RestoreFrames(Frame f, bool[] safe, bool[] flat, byte[] dst, IReadOnlyList<Segment> segs)
    {
        int w = f.W, h = f.H; var p = f.Px;
        Parallel.For(0, w, x =>
        {
            for (int y = 0; y < h;)
            {
                if (flat[y * w + x]) { y++; continue; }
                int e = y + 1;
                while (e < h && !flat[e * w + x] && Near(p, (e * w + x) * 4, (y * w + x) * 4)) e++;
                if (e - y >= 26 && Joined(x, y, (y * w + x) * 4) && Joined(x, e - 1, (y * w + x) * 4) && Thin(x, (y + e) / 2)
                    && !segs.Any(s => s.Line.H * 10 >= (e - y) * 6 && s.Line.Inflate(s.Line.H, 0).Intersects(new Box(x, y, 1, e - y))))
                    for (int q = y; q < e; q++) Buffer.BlockCopy(p, (q * w + x) * 4, dst, (q * w + x) * 4, 4);
                y = e;
            }
        });
        bool Thin(int x, int y)
        {
            int t = 1;
            for (int k = x - 1; k >= 0 && t < 5 && !flat[y * w + k]; k--) t++;
            for (int k = x + 1; k < w && t < 5 && !flat[y * w + k]; k++) t++;
            return t < 5;
        }
        bool Joined(int x, int y, int c)
        {
            for (int yy = Math.Max(0, y - 14); yy <= Math.Min(h - 1, y + 14); yy++)
                for (int xx = Math.Max(0, x - 14); xx <= Math.Min(w - 1, x + 14); xx++)
                    if (safe[yy * w + xx] && Near(p, (yy * w + xx) * 4, c)) return true;
            return false;
        }
    }

    public static byte[] Underlay(Frame f, bool[] safe)
    {
        int w = f.W, h = f.H;
        var src = f.Px;
        var dst = new byte[w * h * 4];
        int bw = (w + Block - 1) / Block, bh = (h + Block - 1) / Block;
        var photo = new bool[bw * bh];
        var avg = new uint[bw * bh];
        Parallel.For(0, bh, by =>
        {
            for (int bx = 0; bx < bw; bx++)
            {
                long r = 0, g = 0, b = 0; int n = 0, bad = 0;
                for (int y = by * Block; y < Math.Min(h, (by + 1) * Block); y++)
                    for (int x = bx * Block; x < Math.Min(w, (bx + 1) * Block); x++)
                    {
                        int i = (y * w + x) * 4;
                        b += src[i]; g += src[i + 1]; r += src[i + 2]; n++;
                        if (!safe[y * w + x]) bad++;
                    }
                avg[by * bw + bx] = (uint)(b / n | (g / n << 8) | (r / n << 16)) | 0xFF000000;
                photo[by * bw + bx] = bad > n * 0.75;
            }
        });
        Parallel.For(0, h, y =>
        {
            int last = -10000; // すぐ左の、残した画素
            var right = new int[w];
            int next = 100000;
            for (int x = w - 1; x >= 0; x--) { if (safe[y * w + x]) next = x; right[x] = next; }
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                int bk = y / Block * bw + x / Block;
                uint c;
                if (safe[y * w + x]) { last = x; c = Get(src, i); }
                else if (photo[bk]) c = avg[bk];
                else if (x - last <= 400) c = Get(src, (y * w + last) * 4);
                else if (right[x] - x <= 400) c = Get(src, (y * w + right[x]) * 4);
                else c = avg[bk];
                Put(dst, i, c);
            }
        });
        return dst;
    }

    /// <summary>文字の場所の背景色(いちばん多い色)と、文字の色(背景からいちばん離れた、よく使われている色)。</summary>
    public static (uint Bg, uint Fg) Colors(Frame f, Box b)
    {
        var count = new Dictionary<uint, (int N, uint C)>();
        for (int y = b.Y; y < b.Bottom; y++)
            for (int x = b.X; x < b.Right; x++)
            {
                uint c = Get(f.Px, (y * f.W + x) * 4);
                uint k = c & 0x00F0F0F0;
                count.TryGetValue(k, out var v);
                count[k] = (v.N + 1, v.N == 0 ? c : v.C);
            }
        var bg = count.Values.OrderByDescending(v => v.N).First().C;
        int min = Math.Max(2, b.W * b.H / 400);
        var fg = count.Values.Where(v => v.N >= min).OrderByDescending(v => Dist(v.C, bg)).Select(v => v.C).FirstOrDefault(bg);
        if (Dist(fg, bg) < 120) fg = Luma(bg) > 128 ? 0xFF404040 : 0xFFE0E0E0;
        return (bg, fg);
    }

    private static int Luma(uint c) => (int)(((c >> 16) & 255) * 3 + ((c >> 8) & 255) * 6 + (c & 255)) / 10;
    private static int Dist(uint a, uint b) => Math.Abs((int)(a & 255) - (int)(b & 255)) + Math.Abs((int)((a >> 8) & 255) - (int)((b >> 8) & 255)) + Math.Abs((int)((a >> 16) & 255) - (int)((b >> 16) & 255));
    private static uint Mix(uint a, uint b, int pct)
    {
        uint M(int sh) => (uint)((((a >> sh) & 255) * (100 - pct) + ((b >> sh) & 255) * pct) / 100) << sh;
        return M(0) | M(8) | M(16) | 0xFF000000;
    }
    private static uint Get(byte[] p, int i) => (uint)(p[i] | p[i + 1] << 8 | p[i + 2] << 16) | 0xFF000000;
    private static void Put(byte[] p, int i, uint c) { p[i] = (byte)c; p[i + 1] = (byte)(c >> 8); p[i + 2] = (byte)(c >> 16); p[i + 3] = 255; }

    private static void Copy(Frame f, byte[] dst, Box b)
    {
        for (int y = b.Y; y < b.Bottom; y++) Buffer.BlockCopy(f.Px, (y * f.W + b.X) * 4, dst, (y * f.W + b.X) * 4, b.W * 4);
    }

    private static void Fill(byte[] dst, Box b, uint c, int w)
    {
        for (int y = b.Y; y < b.Bottom; y++) for (int x = b.X; x < b.Right; x++) Put(dst, (y * w + x) * 4, c);
    }
}
