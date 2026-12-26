using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace StageView.Core;

public sealed record MemoTerm(string Word, string Alias, string Folded);

/// <summary>
/// 映してはいけない言葉のメモ。1行に1つ、「言葉 = 仮の名前」と書けば代わりに出す名前も決められる。
/// OCR の読み違いがあっても見逃さないよう、似た字をそろえたうえで、長い言葉ほど多くの違いを許して探す(隠す側に倒す)。
/// </summary>
public sealed class Memo
{
    public static readonly Memo Empty = new("");
    public string Source { get; }
    public IReadOnlyList<MemoTerm> Terms { get; }

    public Memo(string source)
    {
        Source = source;
        var list = new List<MemoTerm>();
        foreach (var raw in source.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            int eq = line.IndexOfAny(new[] { '=', '＝' });
            // 「=」の左が空なら、行全体を言葉とみなす(書き方の誤りで抜け落ちないように)
            var word = eq > 0 ? line[..eq].Trim() : line;
            var alias = eq > 0 ? line[(eq + 1)..].Trim() : "";
            var f = Fold(word);
            if (f.Length > 0) list.Add(new MemoTerm(word, alias, f));
        }
        Terms = list.OrderByDescending(t => t.Folded.Length).ToList(); // 長い(より具体的な)言葉の仮の名前を優先
    }

    /// <summary>短くて、関係のない文字まで隠しやすい言葉。</summary>
    public IEnumerable<string> ShortWords => Terms.Where(t => t.Folded.Length <= 2).Select(t => t.Word);
    /// <summary>記号だけなどで、探せない行。</summary>
    public IEnumerable<string> Unusable => Source.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !Terms.Any(t => l.StartsWith(t.Word, StringComparison.Ordinal)));

    public MemoTerm? Match(string text) => Find(text, 0);

    /// <summary>メモの言葉に似ているが、隠すほどではないもの。本番前の確認で目立たせる。</summary>
    public MemoTerm? Near(string text) => Match(text) is null ? Find(text, 1) : null;

    private MemoTerm? Find(string text, int extra)
    {
        var f = Fold(text);
        if (f.Length == 0) return null;
        foreach (var t in Terms)
        {
            if (extra > 0 && t.Folded.Length < 3) continue;
            int k = Allowed(t.Folded) + extra;
            if (extra > 0 && k * 2 > t.Folded.Length) continue; // 半分以上違うものまで知らせると、かえって見落とす
            if (Contains(f, t.Folded, k)) return t;
            if (extra == 0 && Truncated(text, t.Folded)) return t;
        }
        return null;
    }

    private static int Allowed(string t)
    {
        bool ascii = t.All(c => c < 128);
        int n = t.Length;
        if (ascii) return n <= 5 ? 0 : n <= 9 ? 1 : Math.Max(2, n / 6);
        return n <= 3 ? 0 : n <= 5 ? 1 : Math.Max(2, n / 5);
    }

    /// <summary>「サンプル商…」のように、欄に入りきらず途中で切れているもの。</summary>
    private static bool Truncated(string text, string term)
    {
        foreach (var dots in new[] { "…", "...", "‥", "・・・", ". . ." })
        {
            int at = text.IndexOf(dots, StringComparison.Ordinal);
            if (at <= 0) continue;
            var head = Fold(text[..at]);
            for (int n = Math.Min(term.Length - 1, head.Length); n >= Math.Max(2, term.Length / 3); n--)
                if (head.EndsWith(term[..n], StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>text のどこかに、違いが k 文字以内で term が含まれるか。</summary>
    private static bool Contains(string text, string term, int k)
    {
        if (k == 0) return text.Contains(term, StringComparison.Ordinal);
        k = Math.Min(k, term.Length - 1);
        var d = new int[term.Length + 1];
        for (int i = 0; i <= term.Length; i++) d[i] = i;
        foreach (var c in text)
        {
            int diag = d[0]; // 先頭はどこから始めてもよいので 0 のまま
            for (int i = 1; i <= term.Length; i++)
            {
                int v = Math.Min(diag + (term[i - 1] == c ? 0 : 1), Math.Min(d[i], d[i - 1]) + 1);
                diag = d[i]; d[i] = v;
            }
            if (d[term.Length] <= k) return true;
        }
        return false;
    }

    /// <summary>空白・記号・濁点を取り、OCR が取り違えやすい字を1つにそろえる。隠すための照合だけに使う(見せる判断には使わない)。</summary>
    public static string Fold(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c0 in s.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c0) == UnicodeCategory.NonSpacingMark) continue;
            var c = c0;
            if (c is >= 'ぁ' and <= 'ゖ') c = (char)(c + 0x60); // ひらがな → カタカナ
            int i = From.IndexOf(c);
            if (i >= 0) c = To[i];
            if (char.IsLetterOrDigit(c) || c == '一') sb.Append(c);
        }
        return sb.ToString();
    }

    private const string From = "ァィゥェォッャュョヮーｰ-‐‑–—―─−ニエロカタトハ○〇oil|!szヘ";
    private const string To   = "アイウ工オツヤユヨワ一一一一一一一一一一二工口力夕卜八000111152ヘ";
}
