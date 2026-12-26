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
    /// <summary>隣の行とつなげて読むと、メモの言葉になる(行の途中で折り返されたもの)。</summary>
    public bool SplitHit { get; init; }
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

/// <summary>人が選んだ扱い。Undecided(自動)なら、文字の種類と見た時期から決まる。</summary>
public enum Decision { Undecided, Show, Alias, Hide }

/// <summary>自動の扱いを決めるための種類。</summary>
public enum Kind { Normal, Sensitive, ListItem, Unreadable }

public sealed class Entry
{
    public string Text { get; set; } = "";
    public Decision Decision { get; set; }
    public string Alias { get; set; } = "";
    public Kind Kind { get; set; }
    /// <summary>リハーサルで見たか。</summary>
    public bool Seen { get; set; }
    /// <summary>同じ一覧に並んでいた文字の番号(0 は一覧ではない)。</summary>
    public int Group { get; set; }
    /// <summary>読み直したときの、違う読み方。メモはこれらとも照合する。</summary>
    public List<string> Readings { get; set; } = new();
}

/// <summary>
/// 何を見せるか。上から順に当てはめる。
/// 1. メモの言葉を含む → 必ず隠す  2. 人が選んだ扱い  3. メール・URL・長い英数字、開いて出てきた一覧、読めない文字 → 隠す
/// 4. リハーサルで見た普通の文字 → 見せる(Strict なら隠す)  5. 見ていない文字 → 隠す
/// </summary>
public sealed class Policy
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Site = new(@"https?[:;]|://|\.sharepoint|sharepoint\.|onmicrosoft|www\.|/sites/|\.com\b|\.co\.jp|\.jp\b", O);
    private static readonly Regex LongToken = new(@"[a-z0-9_\-]{20,}", O);
    private static readonly Regex Domain = new(@"[a-z0-9\-]{2,}[.,](com|net|org|jp|io|dev|cloud|local|example|biz|info)(?![a-z])", O);
    private static readonly Regex Number = new(@"\d[\d\-()]{8,}\d|\d{1,3}(\.\d{1,3}){3}", O);
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _siteNo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _itemNo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MemoTerm?> _memoHit = new(StringComparer.Ordinal);
    private Memo _memo = Memo.Empty;
    private int _group;

    /// <summary>自分で「見せる」にした文字だけを出す(自動では何も見せない)。</summary>
    public bool Strict { get; set; }

    public Memo Memo
    {
        get { lock (_gate) return _memo; }
        set { lock (_gate) { _memo = value; _memoHit.Clear(); } }
    }

    /// <summary>自動では見せないもの(メール・URL・長い英数字・電話番号など)。1つずつ選べば見せられる。</summary>
    public static bool LooksSensitive(string text)
    {
        var k = TextKey.Of(text);
        return IsPictureKey(k) || k.Contains('@') || Site.IsMatch(k) || LongToken.IsMatch(k) || Domain.IsMatch(k) || Number.IsMatch(k);
    }

    private static bool IsPictureKey(string k) => k.StartsWith("(読めない文字", StringComparison.Ordinal);

    public void Set(string text, Decision d, string alias = "")
    {
        lock (_gate)
        {
            var e = GetOrAdd(text);
            e.Decision = d; e.Alias = alias;
        }
    }

    public void Restore(Entry e) { lock (_gate) { _entries[TextKey.Of(e.Text)] = e; _group = Math.Max(_group, e.Group); } }

    private Entry GetOrAdd(string text)
    {
        var k = TextKey.Of(text);
        if (!_entries.TryGetValue(k, out var e))
            _entries[k] = e = new Entry { Text = text, Kind = IsPictureKey(k) ? Kind.Unreadable : LooksSensitive(text) ? Kind.Sensitive : Kind.Normal };
        return e;
    }

    /// <summary>画面に出てきた文字を記録する。seen はリハーサル中だけ true。新しく見たものなら true を返す。</summary>
    public bool Note(string text, bool seen)
    {
        lock (_gate)
        {
            bool fresh = !_entries.ContainsKey(TextKey.Of(text));
            var e = GetOrAdd(text);
            if (!seen || e.Seen) return fresh;
            e.Seen = true;
            return true;
        }
    }

    /// <summary>同じ行の別の読み方を加える。メモに当たるか、メールなどに見えるなら、隠す側に倒す。</summary>
    public void AddReading(string text, string other)
    {
        lock (_gate)
        {
            var e = GetOrAdd(text); var k = TextKey.Of(other);
            if (k == TextKey.Of(text) || e.Readings.Contains(k) || e.Readings.Count >= 8) return;
            e.Readings.Add(k);
            if (e.Kind == Kind.Normal && LooksSensitive(k)) e.Kind = Kind.Sensitive;
            _memoHit.Remove(TextKey.Of(text));
        }
    }

    public bool IsSeen(string key) { lock (_gate) return _entries.TryGetValue(key, out var e) && e.Seen; }
    public bool IsListItem(string key) { lock (_gate) return _entries.TryGetValue(key, out var e) && e.Group > 0; }

    /// <summary>
    /// 開いて出てきた一覧の行として記録する。先に普通の文字として見ていたものは種類を変えない
    /// (一覧のすぐ上にある見出しや欄の文字まで巻き込まないため)。
    /// </summary>
    public void NoteList(IReadOnlyList<Segment> rows)
    {
        lock (_gate)
        {
            int g = rows.Select(r => _entries.TryGetValue(r.Key, out var e) ? e.Group : 0).FirstOrDefault(v => v > 0);
            if (g == 0) g = ++_group;
            foreach (var r in rows)
            {
                if (_entries.TryGetValue(r.Key, out var old) && old.Seen) continue;
                var e = GetOrAdd(r.Text);
                e.Group = g;
                if (e.Kind == Kind.Normal) e.Kind = Kind.ListItem;
            }
        }
    }

    public List<Entry> Snapshot()
    {
        lock (_gate) return _entries.Values.Select(e => new Entry { Text = e.Text, Decision = e.Decision, Alias = e.Alias, Kind = e.Kind, Seen = e.Seen, Group = e.Group, Readings = e.Readings.ToList() }).ToList();
    }

    public MemoTerm? MemoHit(string key)
    {
        lock (_gate)
        {
            if (_memo.Terms.Count == 0) return null;
            if (!_memoHit.TryGetValue(key, out var t))
            {
                if (_memoHit.Count > 50_000) _memoHit.Clear();
                t = _memo.Match(key);
                if (t is null && _entries.TryGetValue(key, out var e)) t = e.Readings.Select(_memo.Match).FirstOrDefault(m => m is not null);
                _memoHit[key] = t;
            }
            return t;
        }
    }

    /// <summary>この文字をそのまま見せてよいか。</summary>
    public bool Shows(string key)
    {
        if (MemoHit(key) is not null) return false;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var e)) return false;
            return e.Decision == Decision.Show || (e.Decision == Decision.Undecided && !Strict && e.Seen && e.Kind == Kind.Normal);
        }
    }

    /// <summary>今の扱いと、その理由(操作パネルに出す)。</summary>
    public string Explain(string key)
    {
        if (MemoHit(key) is { } m) return m.Alias.Length > 0 ? $"隠す(メモ → {m.Alias})" : "隠す(メモ)";
        if (Shows(key)) return "見せる";
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var e)) return "隠す";
            if (e.Decision == Decision.Alias) return e.Alias.Length > 0 ? "仮の名前" : "隠す";
            if (e.Decision == Decision.Hide) return "隠す";
            return e.Kind switch
            {
                Kind.Sensitive => "隠す(メール・URL など)",
                Kind.ListItem => "隠す(一覧の中)",
                Kind.Unreadable => "隠す(読めない)",
                _ => e.Seen ? "隠す(厳しいモード)" : "隠す(本番で初めて出た)",
            };
        }
    }

    /// <summary>文字だけで見せてよいと言えるか。1文字だけの読み取りは、別の文字列の切れ端かもしれないので認めない(絵の照合に任せる)。</summary>
    public bool IsShown(Segment s) => !s.SplitHit && s.Key.Length > 1 && Shows(s.Key);

    /// <summary>番号を振り直す。リハーサル中に付いた番号を、本番へ持ち込まないため。</summary>
    public void ResetNumbers() { lock (_gate) { _itemNo.Clear(); _siteNo.Clear(); } }

    /// <summary>一覧の隠す行に番号を付ける。番号は文字ごとに覚えるので、スクロールしても、選んだ後の欄に出ても、同じ番号になる。</summary>
    public void NumberItem(Segment s) { lock (_gate) if (!_itemNo.ContainsKey(s.Key)) _itemNo[s.Key] = _itemNo.Count + 1; }

    /// <summary>代わりに出す文字。null なら灰色の帯にする。</summary>
    public string? Substitute(Segment s)
    {
        var memo = MemoHit(s.Key);
        lock (_gate)
        {
            _entries.TryGetValue(s.Key, out var e);
            if (e is { Decision: Decision.Alias, Alias.Length: > 0 }) return e.Alias;
            if (memo is { Alias.Length: > 0 }) return memo.Alias;
            if (e?.Decision == Decision.Hide) return null;
            if (_itemNo.TryGetValue(s.Key, out var item)) return "項目 " + item;
            if (memo is not null) return null;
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
