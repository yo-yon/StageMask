using System;
using System.Collections.Generic;
using System.Linq;

namespace StageView.Core;

/// <summary>
/// OCR の結果を、目に見える「ひと続きの行」にまとめ直す。OCR は1つの項目を1文字ずつに割ることがあり、
/// そのまま使うと「の」だけが許可され、別の文字列の一部として見えてしまうため、判断は必ず行の単位で行う。
/// </summary>
public static class Lines
{
    public static List<Segment> Merge(IReadOnlyList<Segment> segs, bool[] safe, int w, int h)
    {
        var line = segs.Select(s => Grow(s.Box, safe, w, h)).ToArray();
        var parent = Enumerable.Range(0, segs.Count).ToArray();
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        for (int i = 0; i < segs.Count; i++)
            for (int j = i + 1; j < segs.Count; j++)
            {
                Box a = segs[i].Box, b = segs[j].Box;
                int ov = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
                if (ov * 2 < Math.Min(a.H, b.H)) continue;
                if (line[i].Intersects(b) || line[j].Intersects(a)) parent[Root(j)] = Root(i);
            }
        var res = new List<Segment>();
        foreach (var g in Enumerable.Range(0, segs.Count).GroupBy(Root))
        {
            var ws = g.SelectMany(i => segs[i].Words).OrderBy(x => x.Box.X).ToArray();
            var box = g.Select(i => segs[i].Box).Aggregate((p, q) => p.Union(q));
            var ln = g.Select(i => line[i]).Aggregate((p, q) => p.Union(q));
            res.Add(new Segment(string.Join(" ", ws.Select(x => x.Text)), box, ws) { Line = ln });
        }
        return res;
    }

    /// <summary>文字の場所から、文字の高さ程度のすき間までを「続いている」とみなして左右へ広げ、線のある所ぴったりにそろえる。</summary>
    private static Box Grow(Box s, bool[] safe, int w, int h)
    {
        int y0 = Math.Max(0, s.Y - s.H / 4), y1 = Math.Min(h, s.Bottom + s.H / 4), gap = Math.Max(8, s.H * 9 / 10);
        bool Ink(int x) { for (int y = y0; y < y1; y++) if (!safe[y * w + x]) return true; return false; }
        int l = Math.Clamp(s.X, 0, w - 1), r = Math.Clamp(s.Right - 1, 0, w - 1);
        for (int x = l - 1, last = l; x >= 0 && last - x <= gap; x--) if (Ink(x)) last = l = x;
        for (int x = r + 1, last = r; x < w && x - last <= gap; x++) if (Ink(x)) last = r = x;
        while (l < r && !Ink(l)) l++;
        while (r > l && !Ink(r)) r--;
        bool Row(int y) { for (int x = l; x <= r; x++) if (!safe[y * w + x]) return true; return false; }
        while (y0 < y1 - 1 && !Row(y0)) y0++;
        while (y1 > y0 + 1 && !Row(y1 - 1)) y1--;
        return new Box(l, y0, r - l + 1, y1 - y0);
    }

    /// <summary>行の中に、OCR が読んでいない「文字列らしい長さ」の線があるか。アイコン1つ分までは許す。</summary>
    public static bool HasUnreadText(Segment s, bool[] safe, int w)
    {
        int from = -1, last = -1, limit = Math.Max(12, s.Box.H * 3 / 2);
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
}

/// <summary>
/// リハーサルで見た行の「絵」と、その時に読めた文字の組。本番で OCR の読み方が揺れても、
/// 画素がまったく同じなら同じ行だと分かる。見せてよいかは、組になった文字の扱いで決まる(後から隠すに変えれば、絵も隠れる)。
/// </summary>
public sealed class LineMemory
{
    private readonly object _gate = new();
    private readonly Dictionary<ulong, HashSet<string>> _keys = new();

    public void Add(ulong hash, string key)
    {
        lock (_gate) { if (!_keys.TryGetValue(hash, out var s)) _keys[hash] = s = new(StringComparer.Ordinal); s.Add(key); }
    }

    public bool IsShown(ulong hash, Policy p)
    {
        string[] ks;
        lock (_gate) { if (!_keys.TryGetValue(hash, out var s)) return false; ks = s.ToArray(); }
        var ds = ks.Select(p.DecisionOf).ToArray();
        return ds.Contains(Decision.Show) && !ds.Contains(Decision.Hide) && !ds.Contains(Decision.Alias);
    }

    public Dictionary<ulong, string[]> Snapshot() { lock (_gate) return _keys.ToDictionary(k => k.Key, k => k.Value.ToArray()); }
}
