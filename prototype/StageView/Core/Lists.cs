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
    public static List<(Segment Row, Box Label)> Find(IReadOnlyList<Segment> segs) => Groups(segs).SelectMany(g => g).ToList();

    public static List<List<(Segment Row, Box Label)>> Groups(IReadOnlyList<Segment> segs)
    {
        var res = new List<List<(Segment, Box)>>();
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
            res.Add(run.Select(s => (s, new Box(x, Mid(s) - h / 2, h * 6, h))).ToList());
        }
        return res;
    }

    /// <summary>
    /// 自動では見せない一覧の行を返す。左のメニューのように最初から並んでいるものは含めず、次のどれかに当たるものだけ:
    /// メール・URL などの行がある / まわりの画面がそのままで、行だけが新しく現れた(ドロップダウンを開いた) / 前に見た一覧の続き。
    /// </summary>
    public static List<List<Segment>> Opened(IReadOnlyList<Segment> now, IReadOnlyList<Segment> before, Policy policy)
    {
        static bool Same(Segment a, Segment b) => a.Key == b.Key && Math.Abs(a.Box.X - b.Box.X) <= 6 && Math.Abs(a.Box.Y - b.Box.Y) <= 6;
        var res = new List<List<Segment>>();
        foreach (var g in Groups(now))
        {
            var rows = g.Select(r => r.Row).ToList();
            bool hit = rows.Any(r => Policy.LooksSensitive(r.Text) || policy.IsListItem(r.Key));
            if (!hit && before.Count > 0)
            {
                var fresh = rows.Where(r => !before.Any(p => Same(p, r))).ToList();
                if (fresh.Count >= 2 && fresh.Count * 2 >= rows.Count)
                {
                    var area = rows.Select(r => r.Line).Aggregate((a, b) => a.Union(b)).Inflate(24, 24);
                    var around = before.Where(p => !p.Line.Intersects(area)).ToList();
                    int kept = around.Count(p => now.Any(n => Same(p, n)));
                    hit = kept >= 3 && kept * 10 >= around.Count * 6;
                }
            }
            if (hit) res.Add(rows);
        }
        return res;
    }

    private static int Mid(Segment s) => s.Box.Y + s.Box.H / 2;
}
