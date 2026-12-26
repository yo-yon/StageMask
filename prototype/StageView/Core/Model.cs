using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace StageView.Core;

public readonly record struct Box(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
    public bool Intersects(Box o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;
    public Box Union(Box o) { int x = Math.Min(X, o.X), y = Math.Min(Y, o.Y); return new(x, y, Math.Max(Right, o.Right) - x, Math.Max(Bottom, o.Bottom) - y); }
    public Box Inflate(int dx, int dy) => new(X - dx, Y - dy, W + dx * 2, H + dy * 2);
    public Box Clip(int w, int h) { int x = Math.Clamp(X, 0, w), y = Math.Clamp(Y, 0, h); return new(x, y, Math.Clamp(Right, x, w) - x, Math.Clamp(Bottom, y, h) - y); }
}

/// <summary>BGRA 32bit の画像。Stride は常に Width*4。</summary>
public sealed record Frame(byte[] Px, int W, int H);

public readonly record struct Word(string Text, Box Box);

/// <summary>ひとまとまりの文字(ボタンの名前、ドロップダウンの1項目など)。見せる・隠すはこの単位で決める。</summary>
public sealed record Segment(string Text, Box Box, IReadOnlyList<Word> Words)
{
    public string Key { get; } = TextKey.Of(Text);
    /// <summary>読めなかった部分も含む、目に見える行の範囲。</summary>
    public Box Line { get; init; } = Box;
    public ulong Hash { get; init; }
    /// <summary>絵が、前にきちんと読めた行と画素まで同じ。</summary>
    public bool Known { get; init; }
    public bool Unread => Key.Length == 0;
}

public static class TextKey
{
    /// <summary>何度読んでも読めなかった行の名前。一覧では絵を見て選んでもらう。</summary>
    public static string Picture(ulong hash) => $"(読めない文字 {hash & 0xFFFFFF:X6})";
    public static bool IsPicture(string s) => s.StartsWith("(読めない文字 ", StringComparison.Ordinal);

    /// <summary>照合用の形。全角・半角と空白の違いだけをそろえる。読み違いの補正はしない(似た別の文字を通さないため)。</summary>
    public static string Of(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormKC)) if (!char.IsWhiteSpace(c)) sb.Append(c);
        return sb.ToString();
    }
}

public static class Segmenter
{
    /// <summary>OCR の1行を、大きなすき間で分ける(横に並んだ別の項目が1つにくっつくと、照合できなくなるため)。</summary>
    public static IEnumerable<Segment> Split(IReadOnlyList<Word> line)
    {
        var ws = line.Where(w => w.Box.W > 0 && w.Box.H > 0 && !string.IsNullOrWhiteSpace(w.Text)).OrderBy(w => w.Box.X).ToList();
        if (ws.Count == 0) yield break;
        int h = Math.Max(8, ws.Max(w => w.Box.H));
        var cur = new List<Word> { ws[0] };
        for (int i = 1; i < ws.Count; i++)
        {
            if (ws[i].Box.X - cur[^1].Box.Right > h * 1.3) { yield return Make(cur); cur = new(); }
            cur.Add(ws[i]);
        }
        yield return Make(cur);
    }

    private static Segment Make(List<Word> ws)
    {
        var b = ws[0].Box;
        foreach (var w in ws) b = b.Union(w.Box);
        return new Segment(string.Join(" ", ws.Select(w => w.Text)), b, ws.ToArray());
    }
}

public enum Decision { Undecided, Show, Alias, Hide }

public sealed class Entry
{
    public string Text { get; set; } = "";
    public Decision Decision { get; set; }
    public string Alias { get; set; } = "";
}

/// <summary>何を見せるか。「見せる」と決めた文字だけがそのまま出る。決めていない文字は、必ず読めない形になる。</summary>
public sealed class Policy
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Site = new(@"https?[:;]|://|\.sharepoint|sharepoint\.|onmicrosoft|www\.|/sites/|\.com\b|\.co\.jp|\.jp\b", O);
    private static readonly Regex LongToken = new(@"[a-z0-9_\-]{20,}", O);
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _siteNo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _itemNo = new(StringComparer.Ordinal);

    /// <summary>「まとめて見せる」の対象から外すもの(メール・URL・長い英数字)。1つずつ選べば見せられる。</summary>
    public static bool LooksSensitive(string text)
    {
        var k = TextKey.Of(text);
        return IsPictureKey(k) || k.Contains('@') || Site.IsMatch(k) || LongToken.IsMatch(k);
    }

    private static bool IsPictureKey(string k) => k.StartsWith("(読めない文字", StringComparison.Ordinal);

    public void Set(string text, Decision d, string alias = "")
    {
        lock (_gate) _entries[TextKey.Of(text)] = new Entry { Text = text, Decision = d, Alias = alias };
    }

    /// <summary>画面に出てきた文字を一覧に加える。新しく加えたら true。</summary>
    public bool Note(string text)
    {
        lock (_gate) return _entries.TryAdd(TextKey.Of(text), new Entry { Text = text });
    }

    public List<Entry> Snapshot() { lock (_gate) return _entries.Values.Select(e => new Entry { Text = e.Text, Decision = e.Decision, Alias = e.Alias }).ToList(); }

    public Decision DecisionOf(string key) { lock (_gate) return _entries.TryGetValue(key, out var e) ? e.Decision : Decision.Undecided; }

    /// <summary>文字だけで見せてよいと言えるか。1文字だけの読み取りは、別の文字列の切れ端かもしれないので認めない(絵の照合に任せる)。</summary>
    public bool IsShown(Segment s) => s.Key.Length > 1 && DecisionOf(s.Key) == Decision.Show;

    /// <summary>番号を振り直す。リハーサル中に付いた番号を、本番へ持ち込まないため。</summary>
    public void ResetNumbers() { lock (_gate) { _itemNo.Clear(); _siteNo.Clear(); } }

    /// <summary>一覧の隠す行に番号を付ける。番号は文字ごとに覚えるので、スクロールしても、選んだ後の欄に出ても、同じ番号になる。</summary>
    public void NumberItem(Segment s) { lock (_gate) if (!_itemNo.ContainsKey(s.Key)) _itemNo[s.Key] = _itemNo.Count + 1; }

    /// <summary>代わりに出す文字。null なら灰色の帯にする。</summary>
    public string? Substitute(Segment s)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(s.Key, out var e))
            {
                if (e.Decision == Decision.Alias && e.Alias.Length > 0) return e.Alias;
                if (e.Decision == Decision.Hide) return null;
            }
            if (_itemNo.TryGetValue(s.Key, out var item)) return "項目 " + item;
            // 視聴者に「何の欄か」が伝わるように、形で分かるものは種類の名前にする
            if (s.Key.Contains('@')) return "user@example.com";
            if (Site.IsMatch(s.Key))
            {
                if (!_siteNo.TryGetValue(s.Key, out var n)) _siteNo[s.Key] = n = _siteNo.Count + 1;
                return "サイト " + n;
            }
            return null;
        }
    }
}
