using System;
using System.Collections.Generic;
using System.Linq;

namespace StageView.Core;

/// <summary>
/// ドロップダウンなどの「一覧」を、並び方だけで見分ける: 左端がそろい、行の間隔が等しく、間隔が文字の高さの2倍以上ある3行以上。
/// 間隔の条件は、ふつうの文章(行間が狭い)を一覧と間違えないため。
/// </summary>
public static class Lists
{
    /// <returns>一覧の行 → 仮の名前を書く場所(左端と高さは一覧の中でそろえる)。上から順。</returns>
    public static List<(Segment Row, Box Label)> Find(IReadOnlyList<Segment> segs)
    {
        var res = new List<(Segment, Box)>();
        var rest = segs.OrderBy(s => s.Box.Y).ToList();
        while (rest.Count > 0)
        {
            var run = new List<Segment> { rest[0] };
            rest.RemoveAt(0);
            while (true)
            {
                var a = run[^1];
                int tol = Math.Max(4, a.Box.H / 2);
                var b = rest.FirstOrDefault(s => s.Box.Y > a.Box.Bottom && Math.Abs(s.Box.X - run[0].Box.X) <= tol);
                if (b is null) break;
                int ha = Math.Min(a.Box.H, b.Box.H), hb = Math.Max(a.Box.H, b.Box.H), pitch = Mid(b) - Mid(a);
                if (hb > ha * 1.7 || pitch < hb * 1.9 || pitch > hb * 4.5) break;
                if (run.Count > 1 && Math.Abs(pitch - (Mid(a) - Mid(run[^2]))) > Math.Max(4, hb / 3)) break;
                run.Add(b); rest.Remove(b);
            }
            if (run.Count < 3) { if (run.Count == 2) rest.Insert(0, run[1]); continue; }
            int x = run.Min(s => s.Box.X), h = run.Select(s => s.Box.H).OrderBy(v => v).ElementAt(run.Count / 2);
            foreach (var s in run) res.Add((s, new Box(x, Mid(s) - h / 2, h * 6, h)));
        }
        return res;
    }

    private static int Mid(Segment s) => s.Box.Y + s.Box.H / 2;
}
