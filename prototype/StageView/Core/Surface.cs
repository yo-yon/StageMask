using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace StageView.Core;

/// <summary>
/// 画面を「色のつながった面」に分け、背景・塗り・枠だけを残す。
/// となりの画素とほぼ同じ色でつながる範囲を1つの面とみなし、広い面(背景、ボタンの塗り、なめらかな影)だけを残す。
/// 文字やアイコンの線は、面として小さいので残らない。
/// </summary>
public static class Surface
{
    private const int Big = 200;   // 縦か横がこれ以上なら、背景や枠とみなせる大きさ
    private const int Thick = 24;  // 背景とみなすのに要る厚み

    public static bool[] SafeMask(Frame f)
    {
        int w = f.W, h = f.H, n = w * h;
        var p = f.Px;
        var id = new int[n];
        int parts = Math.Max(1, Math.Min(Environment.ProcessorCount, 16)), rows = (h + parts - 1) / parts;
        Parallel.For(0, parts, k =>
        {
            for (int y = k * rows; y < Math.Min(h, (k + 1) * rows); y++)
                for (int x = 0, i = y * w; x < w; x++, i++)
                {
                    int r = i;
                    if (x > 0 && Near(p, i, i - 1)) r = Root(id, i - 1);
                    if (y > k * rows && Near(p, i, i - w))
                    {
                        int u = Root(id, i - w);
                        if (r == i) r = u; else if (u < r) { id[r] = u; r = u; } else if (r < u) id[u] = r;
                    }
                    id[i] = r;
                }
        });
        for (int k = 1; k < parts; k++)
        {
            int y = k * rows;
            if (y >= h) break;
            for (int i = y * w; i < (y + 1) * w; i++)
                if (Near(p, i, i - w)) { int a = Root(id, i), b = Root(id, i - w); if (a < b) id[b] = a; else if (b < a) id[a] = b; }
        }
        for (int i = 0; i < n; i++) id[i] = id[id[i]]; // 親は必ず前にあるので、前から1回で根に届く

        // 面ごとの大きさ。根の番号を詰め直して小さな表にする
        int count = 0;
        var no = new int[n];
        for (int i = 0; i < n; i++) no[i] = id[i] == i ? count++ : no[id[i]];
        var x0 = new int[count]; var x1 = new int[count]; var y0 = new int[count]; var y1 = new int[count]; var area = new int[count];
        Array.Fill(x0, int.MaxValue); Array.Fill(y0, int.MaxValue);
        for (int y = 0, i = 0; y < h; y++)
            for (int x = 0; x < w; x++, i++)
            {
                int c = no[i];
                if (x < x0[c]) x0[c] = x;
                if (x > x1[c]) x1[c] = x;
                if (y < y0[c]) y0[c] = y;
                y1[c] = y; area[c]++;
            }
        // 0: 残さない  1: 面ごと残す  2: 長い線の所だけ残す  3: 枠かもしれない(後で確かめる)
        var kind = new byte[count];
        var hlines = new List<int>(); var vlines = new List<int>();
        for (int c = 0; c < count; c++)
        {
            int cw = x1[c] - x0[c] + 1, ch = y1[c] - y0[c] + 1, mn = Math.Min(cw, ch), mx = Math.Max(cw, ch);
            long box = (long)cw * ch;
            if (mn >= Thick && mx >= Big && area[c] >= (long)mx * 12) kind[c] = 1;
            // 中に文字の入った塗り(ボタン、名札、印)。太字の「品」「圖」も6割ほど詰まるので、1文字ではありえない横長か、8割以上埋まったものに限る。
            // 中に何もない塗りは、文字の太い線と見分けられないので残さない
            else if (mn >= 14 && area[c] * 100L < box * 99 && ((cw * 10 >= ch * 16 && area[c] * 10L >= box * 6) || area[c] * 10L >= box * 8) && HasHole(no, w, x0[c], y0[c], x1[c], y1[c], c)) kind[c] = 1;
            else if (ch <= 5 && cw >= 40 && area[c] * 10L >= box * 7) { if (cw >= Big) kind[c] = 1; if (cw >= Big || !Outline(p, w, h, x0[c], y0[c], x1[c], y1[c], true)) hlines.Add(c); }
            else if (cw <= 5 && ch >= 26 && area[c] * 10L >= box * 7) { if (ch >= Big) kind[c] = 1; else if (!Outline(p, w, h, x0[c], y0[c], x1[c], y1[c], false)) vlines.Add(c); }
            else if (ch >= 26 && ch < Big && cw <= ch * 7 / 10 && area[c] <= (cw + ch) * 4L) vlines.Add(c); // 丸い端の弧
            else if (mn >= 20 && mx >= 48 && area[c] <= (cw + ch) * 2L * 4) kind[c] = 3;
            else if (mx >= Big) kind[c] = 2;
        }
        // 閉じた細い枠: 高さの中ほどでは左右の端だけに、幅の中ほどでは上下の端だけに線があること(角の丸みは問わない)
        var stray = new int[count]; var side = new int[count * 4];
        for (int y = 0, i = 0; y < h; y++)
            for (int x = 0; x < w; x++, i++)
            {
                int c = no[i];
                if (kind[c] != 3) continue;
                int l = x - x0[c], r = x1[c] - x, t = y - y0[c], b = y1[c] - y, cw = l + r + 1, ch = t + b + 1;
                if (t * 10 >= ch * 3 && b * 10 >= ch * 3) { if (l <= 4) side[c * 4]++; else if (r <= 4) side[c * 4 + 1]++; else stray[c]++; }
                if (l * 10 >= cw * 3 && r * 10 >= cw * 3) { if (t <= 4) side[c * 4 + 2]++; else if (b <= 4) side[c * 4 + 3]++; else stray[c]++; }
            }
        for (int c = 0; c < count; c++)
        {
            if (kind[c] != 3) continue;
            int cw = x1[c] - x0[c] + 1, ch = y1[c] - y0[c] + 1;
            bool frame = stray[c] == 0 && side[c * 4] * 10 >= ch * 3 && side[c * 4 + 1] * 10 >= ch * 3 && side[c * 4 + 2] * 10 >= cw * 3 && side[c * 4 + 3] * 10 >= cw * 3
                && !Outline(p, w, h, x0[c], y0[c], x1[c], Math.Min(y1[c], y0[c] + 4), true) && !Outline(p, w, h, x0[c], Math.Max(y0[c], y1[c] - 4), x1[c], y1[c], true);
            kind[c] = (byte)(frame ? 1 : Math.Max(cw, ch) >= Big ? 2 : 0);
            if (kind[c] == 2 && ch <= 24) hlines.Add(c); // 角だけが丸い、上辺や下辺
        }
        // 短い横線は、同じ幅の線が上下で対になっているときだけ、枠の一部として残す
        foreach (var a in hlines)
            if (kind[a] == 0 && hlines.Any(b => b != a && Math.Abs(x0[a] - x0[b]) <= 6 && Math.Abs(x1[a] - x1[b]) <= 6 && Math.Abs(y0[a] - y0[b]) is >= 20 and < Big)) kind[a] = 1;
        hlines.RemoveAll(c => kind[c] == 0);
        // 縦と横で色がわずかに違う枠は、別々の線に分かれる。上下とも横線の「端」のそばで終わる縦線だけを、枠の一部として残す
        foreach (var v in vlines)
        {
            bool Ends(int y) => hlines.Any(c => y >= y0[c] - 18 && y <= y1[c] + 18 && (Math.Abs(x0[c] - x0[v]) <= 24 || Math.Abs(x1[c] - x1[v]) <= 24));
            if (Ends(y0[v]) && Ends(y1[v])) kind[v] = 1;
        }
        var safe = new bool[n];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, c = no[i];
                if (kind[c] == 1) { safe[i] = true; continue; }
                if (kind[c] != 2) continue;
                int e = x + 1;
                while (e < w && no[y * w + e] == c) e++;
                if (e - x >= Composer.MinRun) for (int q = x; q < e; q++) safe[y * w + q] = true;
                x = e - 1;
            }
        });
        Parallel.For(0, w, x =>
        {
            for (int y = 0; y < h; y++)
            {
                int c = no[y * w + x];
                if (kind[c] != 2) continue;
                int e = y + 1;
                while (e < h && no[e * w + x] == c) e++;
                if (e - y >= Composer.MinRun) for (int q = y; q < e; q++) safe[q * w + x] = true;
                y = e - 1;
            }
        });
        return safe;
    }

    /// <summary>
    /// 残さなかった画素を、いちばん近い残した画素の色で埋める。埋める色は「どこが残ったか」だけで決まり、消した画素自身の色は使わない。
    /// </summary>
    public static byte[] Fill(Frame f, bool[] safe)
    {
        int w = f.W, h = f.H;
        var src = f.Px; var from = new int[w * h]; var dist = new int[w * h];
        const int Far = 1 << 28;
        Parallel.For(0, h, y =>
        {
            int o = y * w, last = -1;
            for (int x = 0; x < w; x++) { if (safe[o + x]) last = x; dist[o + x] = last < 0 ? Far : x - last; from[o + x] = last < 0 ? -1 : o + last; }
            last = -1;
            for (int x = w - 1; x >= 0; x--) { if (safe[o + x]) last = x; if (last >= 0 && last - x < dist[o + x]) { dist[o + x] = last - x; from[o + x] = o + last; } }
        });
        int strips = (w + 63) / 64;
        Parallel.For(0, strips, k =>
        {
            int xa = k * 64, xb = Math.Min(w, xa + 64);
            for (int y = 1; y < h; y++) for (int i = y * w + xa; i < y * w + xb; i++) if (dist[i - w] + 1 < dist[i]) { dist[i] = dist[i - w] + 1; from[i] = from[i - w]; }
            for (int y = h - 2; y >= 0; y--) for (int i = y * w + xa; i < y * w + xb; i++) if (dist[i + w] + 1 < dist[i]) { dist[i] = dist[i + w] + 1; from[i] = from[i + w]; }
        });
        var dst = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w; i < (y + 1) * w; i++)
            {
                int s = from[i] < 0 ? -1 : from[i] * 4;
                if (s >= 0) { dst[i * 4] = src[s]; dst[i * 4 + 1] = src[s + 1]; dst[i * 4 + 2] = src[s + 2]; }
                else dst[i * 4] = dst[i * 4 + 1] = dst[i * 4 + 2] = 128;
                dst[i * 4 + 3] = 255;
            }
        });
        return dst;
    }

    /// <summary>塗りの内側に文字が入っているか。文字なら、にじみも含めて細かな面がたくさんできる(太字の「口」のような単純な穴とは数が違う)。</summary>
    private static bool HasHole(int[] no, int w, int x0, int y0, int x1, int y1, int c)
    {
        var seen = new HashSet<int>();
        for (int y = y0 + 3; y <= y1 - 3; y++)
            for (int x = x0 + 3; x <= x1 - 3; x++) { int q = no[y * w + x]; if (q != c && seen.Add(q) && seen.Count >= 24) return true; }
        return false;
    }

    /// <summary>
    /// 細い線が「枠線」ではなく「太い文字の輪郭のにじみ」か。にじみなら、片側が文字の色、反対側が背景の色で、線はその中間の色になる。
    /// </summary>
    private static bool Outline(byte[] p, int w, int h, int x0, int y0, int x1, int y1, bool horizontal)
    {
        int bad = 0, n = 0;
        for (int k = 1; k <= 9; k++)
        {
            int x = horizontal ? x0 + (x1 - x0) * k / 10 : (x0 + x1) / 2, y = horizontal ? (y0 + y1) / 2 : y0 + (y1 - y0) * k / 10;
            int ax = horizontal ? x : x0 - 3, ay = horizontal ? y0 - 3 : y, bx = horizontal ? x : x1 + 3, by = horizontal ? y1 + 3 : y;
            if (ax < 0 || ay < 0 || bx >= w || by >= h) continue;
            int a = (ay * w + ax) * 4, b = (by * w + bx) * 4, d = 0;
            for (int q = 0; q < 3; q++) d += Math.Abs(p[a + q] - p[b + q]);
            n++;
            if (d > 60) bad++;
        }
        return bad * 2 > n;
    }

    private static int Root(int[] id, int i) { while (id[i] != i) i = id[i] = id[id[i]]; return i; }

    private static bool Near(byte[] p, int a, int b)
    {
        a *= 4; b *= 4;
        return Math.Abs(p[a] - p[b]) <= 3 && Math.Abs(p[a + 1] - p[b + 1]) <= 3 && Math.Abs(p[a + 2] - p[b + 2]) <= 3;
    }
}
