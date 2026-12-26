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
/// 1. 下絵: 背景・塗り・枠などの広い面だけを残し、文字やアイコンの線は、いちばん近い背景の色で埋める(Surface)。
/// 2. 覚えた小さな絵(アイコン)だけを戻す。
/// 3. 「見せる」と決めた文字だけを戻す。
/// 4. それ以外の文字の場所は塗りつぶし、帯か仮の名前にする。
/// </summary>
public static class Composer
{
    public const int MinRun = 72;

    public static Published Compose(Frame src, bool[] safe, byte[] baseImg, bool[] flat, IReadOnlyList<Box> ends, IReadOnlyList<Segment> segs, Policy policy, IconMemory icons, bool learn)
    {
        int w = src.W, h = src.H;
        baseImg = (byte[])baseImg.Clone();
        foreach (var b in ends) Copy(src, baseImg, b);

        var shown = new List<Segment>();
        var hidden = new List<Segment>();
        foreach (var s in segs)
        {
            if (s.Unread) continue; // 下絵の段階で消えている
            if (s.Known && !s.SplitHit && policy.Shows(s.Key)) { shown.Add(s); Copy(src, baseImg, s.Line); }
            else if (policy.IsShown(s) && !HasUnreadGap(s, safe, w, h)) { shown.Add(s); Copy(src, baseImg, s.Box.Inflate(2, 2).Clip(w, h)); }
            else hidden.Add(s);
        }

        foreach (var c in IconMemory.FromLines(segs.Where(s => s.Unread).Select(s => s.Line), flat, w).Concat(IconMemory.Find(flat, w, h)).Distinct())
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
            // 下絵の段階で線は消えている。特に大きな文字だけは、太い線が面とみなされる恐れがあるので塗りつぶす
            if (s.Line.H >= 60) Fill(baseImg, b, bg, w);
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

    /// <summary>
    /// 行やアイコンを探すための線の地図。面と面の境目(ボタンの丸い角など)のにじみは文字ではないので、線に数えない。
    /// 数えないだけで、その画素が見えるようになるわけではない(下絵ではどちらにしても消えている)。
    /// </summary>
    public static bool[] StrokeMask(bool[] flat, byte[] under, int w, int h)
    {
        var r = (bool[])flat.Clone();
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (flat[i]) continue;
                bool edge = false;
                for (int d = 1; d <= 3 && !edge; d++)
                    edge = (x >= d && Far(under, i, i - d)) || (x + d < w && Far(under, i, i + d)) || (y >= d && Far(under, i, i - d * w)) || (y + d < h && Far(under, i, i + d * w));
                if (edge) r[i] = true;
            }
        });
        return r;
    }

    private static bool Far(byte[] p, int a, int b) => Math.Abs(p[a * 4] - p[b * 4]) + Math.Abs(p[a * 4 + 1] - p[b * 4 + 1]) + Math.Abs(p[a * 4 + 2] - p[b * 4 + 2]) > 18;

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
