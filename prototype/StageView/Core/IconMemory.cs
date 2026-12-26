using System;
using System.Collections.Generic;
using System.Linq;

namespace StageView.Core;

/// <summary>
/// リハーサルで見た小さな絵(アイコン)を覚える。画素がまったく同じときだけ「知っている絵」とみなす。
/// 横長のものは覚えない(OCR が読み落とした文字を、絵として覚えてしまわないように)。
/// </summary>
public sealed class IconMemory
{
    private const int Cell = 4;
    public const int MaxSize = 72;
    private readonly HashSet<ulong> _known = new();
    private readonly object _gate = new();

    public void Add(ulong h) { lock (_gate) _known.Add(h); }
    public bool Contains(ulong h) { lock (_gate) return _known.Contains(h); }
    public ulong[] Snapshot() { lock (_gate) return _known.ToArray(); }

    /// <summary>まわりから離れて置かれた、正方形に近い小さな絵の場所。</summary>
    public static List<Box> Find(bool[] safe, int w, int h)
    {
        int cw = (w + Cell - 1) / Cell, ch = (h + Cell - 1) / Cell;
        var on = new bool[cw * ch];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) if (!safe[y * w + x]) on[y / Cell * cw + x / Cell] = true;
        var seen = new bool[cw * ch];
        var stack = new Stack<int>();
        var found = new List<Box>();
        for (int i = 0; i < on.Length; i++)
        {
            if (!on[i] || seen[i]) continue;
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = 0, y1 = 0;
            seen[i] = true; stack.Push(i);
            while (stack.Count > 0)
            {
                int c = stack.Pop(), cx = c % cw, cy = c / cw;
                x0 = Math.Min(x0, cx); x1 = Math.Max(x1, cx); y0 = Math.Min(y0, cy); y1 = Math.Max(y1, cy);
                // 2マスまで離れた線はつながっているとみなす(文字列が1文字ずつの「絵」に分かれないように)
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int nx = cx + dx, ny = cy + dy;
                        if (nx < 0 || ny < 0 || nx >= cw || ny >= ch) continue;
                        int n = ny * cw + nx;
                        if (on[n] && !seen[n]) { seen[n] = true; stack.Push(n); }
                    }
            }
            if ((x1 - x0 + 1) * Cell > MaxSize + Cell || (y1 - y0 + 1) * Cell > MaxSize + Cell) continue;
            // 線のある画素ぴったりの範囲にする(置かれた位置が数画素ずれても、同じ絵と分かるように)
            int px0 = int.MaxValue, py0 = int.MaxValue, px1 = -1, py1 = -1;
            for (int y = y0 * Cell; y < Math.Min(h, (y1 + 1) * Cell); y++)
                for (int x = x0 * Cell; x < Math.Min(w, (x1 + 1) * Cell); x++)
                    if (!safe[y * w + x]) { px0 = Math.Min(px0, x); px1 = Math.Max(px1, x); py0 = Math.Min(py0, y); py1 = Math.Max(py1, y); }
            var b = new Box(px0, py0, px1 - px0 + 1, py1 - py0 + 1);
            if (b.W < 3 || b.H < 3 || !IconShaped(safe, w, b)) continue;
            if (HasNeighbor(safe, w, b)) continue; // 読み落とした文字列の中の1文字かもしれない。文字の隣のアイコンは行の絵(LineMemory)で扱う
            found.Add(b);
        }
        return found;
    }

    /// <summary>
    /// 行のうち、アイコンとして扱えるもの。行はすき間でつながった文字をまとめたものなので、
    /// 単独で1つの行になった小さな形は、文字列の一部ではない。
    /// </summary>
    public static List<Box> FromLines(IEnumerable<Box> lines, bool[] flat, int w)
        => lines.Where(b => b.W <= MaxSize && b.H <= MaxSize && IconShaped(flat, w, b)).ToList();

    /// <summary>アイコンの形か。正方形に近いか、「⌄」のように少し横長でも、ひと続きの1本の線だけでできているもの(2文字以上の文字列は含めない)。</summary>
    public static bool IconShaped(bool[] flat, int w, Box b)
    {
        if (b.W <= b.H * 1.5) return true;
        if (b.W > b.H * 4 || b.W > MaxSize) return false;
        var seen = new bool[b.W * b.H];
        int groups = 0;
        var st = new Stack<int>();
        for (int i = 0; i < seen.Length; i++)
        {
            if (seen[i] || flat[(b.Y + i / b.W) * w + b.X + i % b.W]) continue;
            if (++groups > 1) return false;
            seen[i] = true; st.Push(i);
            while (st.Count > 0)
            {
                int c = st.Pop(), cx = c % b.W, cy = c / b.W;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = cx + dx, y = cy + dy;
                        if (x < 0 || y < 0 || x >= b.W || y >= b.H || seen[y * b.W + x] || flat[(b.Y + y) * w + b.X + x]) continue;
                        seen[y * b.W + x] = true; st.Push(y * b.W + x);
                    }
            }
        }
        return groups == 1;
    }

    private static bool HasNeighbor(bool[] safe, int w, Box b)
    {
        int g = Math.Max(16, Math.Max(b.W, b.H) * 9 / 10);
        for (int y = b.Y; y < b.Bottom; y++)
        {
            for (int x = Math.Max(0, b.X - g); x < b.X; x++) if (!safe[y * w + x]) return true;
            for (int x = b.Right; x < Math.Min(w, b.Right + g); x++) if (!safe[y * w + x]) return true;
        }
        return false;
    }

    public static ulong Hash(Frame f, Box b)
    {
        ulong h = 14695981039346656037;
        void Mix(byte v) { h ^= v; h *= 1099511628211; }
        Mix((byte)b.W); Mix((byte)b.H);
        for (int y = b.Y; y < b.Bottom; y++)
            for (int x = b.X; x < b.Right; x++)
            {
                int i = (y * f.W + x) * 4;
                Mix(f.Px[i]); Mix(f.Px[i + 1]); Mix(f.Px[i + 2]);
            }
        return h;
    }
}
