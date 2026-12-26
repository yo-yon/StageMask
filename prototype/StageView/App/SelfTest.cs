using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StageView.Core;

namespace StageView.App;

/// <summary>
/// 画面を使わない試験。ブラウザーで撮った画像を順に流し、「見せない」と決めた文字の線が1画素でも残っていないかを調べる。
/// 使い方: StageView.exe --selftest 画像のフォルダー 出力のフォルダー
/// </summary>
internal static class SelfTest
{
    private sealed record Item(string Text, double X, double Y, double W, double H, bool Secret);
    private static readonly JsonSerializerOptions J = new() { PropertyNameCaseInsensitive = true };

    // すべて架空の名前
    private const string MemoText = "サンプル商事 = A社\nダミー工業 = B社\n架空 次郎 = 担当者\n架空会計";

    public static async Task<int> RunAsync(string input, string output)
    {
        Directory.CreateDirectory(output);
        using var log = new StreamWriter(Path.Combine(output, "result.txt")) { AutoFlush = true };
        var ocr = new OcrReader();
        log.WriteLine($"OCR: {ocr.Language}  CPU: {Environment.ProcessorCount}");
        if (!ocr.Available) return 2;
        int renumbered = 0, blindLeaks = 0, leaks = 0, secrets = 0, pub = 0, pubShown = 0, unread = 0;
        var tally = new Dictionary<string, (int L, int S, int V, int P)>();
        foreach (var dir in Directory.GetDirectories(input).OrderBy(x => x))
        {
            var files = Directory.GetFiles(dir, "*.png").OrderBy(x => x).ToList();
            foreach (var mode in new[] { "厳しいモード", "自動", "自動+メモ" })
            {
            var policy = new Policy { Strict = mode == "厳しいモード" };
            if (mode == "自動+メモ") policy.Memo = new Memo(MemoText);
            log.WriteLine($"== {Path.GetFileName(dir)} {mode}");
            var icons = new IconMemory();
            var lines = new LineMemory();
            // リハーサル: 1枚ずつ読み、見せてよい項目(試験用の正解)に重なる文字だけを「見せる」にする
            var reh = new Pipeline(ocr.ReadAsync, policy, icons, lines) { Rehearsal = true };
            foreach (var f in files.Where(f => Path.GetFileName(f).StartsWith("r") || (mode == "自動+メモ" && Path.GetFileName(f).StartsWith("n"))).OrderBy(f => Path.GetFileName(f)[0] == 'n').ThenBy(f => f))
            {
                var fr = Load(f); var items = Items(f);
                await reh.ProcessAsync(fr);
                foreach (var s in reh.Segments.Where(s => !s.Unread))
                {
                    // 自動のときは、人が選ぶのは一覧の「カスタム値の入力」1行だけ。ほかは何も操作しない
                    if (!policy.Strict && !items.Any(i => i.Text == "カスタム値の入力" && ToBox(i).Intersects(s.Box))) continue;
                    if (!items.Any(i => i.Secret && ToBox(i).Intersects(s.Box)) && items.Any(i => !i.Secret && ToBox(i).Intersects(s.Box))) policy.Set(s.Text, Decision.Show);
                }
            }
            policy.ResetNumbers();
            if (policy.Memo.Terms.Count > 0) log.WriteLine($"  食い違った読み方: {string.Join(" / ", policy.Snapshot().SelectMany(e => e.Readings.Where(t => Memo.Fold(t) != Memo.Fold(e.Text)).Select(t => TextKey.Of(e.Text) + " ⇔ " + t)))}");
            int l0 = leaks, s0 = secrets, v0 = pubShown, p0 = pub;
            var names = new Dictionary<string, HashSet<string>>();
            var live = new Pipeline(ocr.ReadAsync, policy, icons, lines);
            // OCR が何も読めなかった場合。それでも隠すべき文字が残らないこと
            var blind = new Pipeline((_, _) => Task.FromResult(new List<IReadOnlyList<Word>>()), policy, icons, lines);
            foreach (var f in files.Where(f => Path.GetFileName(f).StartsWith("p")))
            {
                var fr = Load(f); var items = Items(f);
                var p = await live.ProcessAsync(fr);
                var name = Path.GetFileName(dir) + "/" + Path.GetFileNameWithoutExtension(f);
                if (p is null) { log.WriteLine($"{name}: 変化なし"); continue; }
                Save(p, Path.Combine(output, Path.GetFileName(dir) + "_" + mode + "_" + Path.GetFileName(f)));
                var q = await blind.ProcessAsync(fr);
                foreach (var i in items)
                {
                    var b = ToBox(i).Clip(fr.W, fr.H);
                    if (b.W < 4 || b.H < 4) continue;
                    double kept = KeptInk(fr, p.Frame, b);
                    if (i.Secret)
                    {
                        secrets++;
                        var hit = live.Segments.FirstOrDefault(s => !s.Unread && s.Line.Intersects(b));
                        if (hit is not null && policy.Substitute(hit) is { } nm && nm.StartsWith("項目")) { if (!names.TryGetValue(i.Text, out var set)) names[i.Text] = set = new(); set.Add(nm); }
                        if (q is not null && KeptInk(fr, q.Frame, b) > 0.005) { blindLeaks++; log.WriteLine($"  OCR 全滅時の漏れ: {i.Text}"); }
                        if (!live.Segments.Any(s => !s.Unread && s.Box.Intersects(b))) { unread++; log.WriteLine($"  未読(消えていれば正常): {i.Text}"); }
                        if (kept > 0.005) { leaks++; log.WriteLine($"  漏れ {kept:P1}: {i.Text} (読み取り: {hit?.Text})"); }
                    }
                    else { pub++; if (kept > 0.9) pubShown++; else log.WriteLine($"  見せてよいが出ていない {kept:P0}: {i.Text}"); }
                }
                log.WriteLine($"{name} {fr.W}x{fr.H}: OCR {live.LastOcrMs:0}ms 合成 {live.LastComposeMs:0}ms 見せた {p.Shown} 置き換え {p.Replaced}");
                foreach (var s in live.Segments.Where(s => !s.Unread)) log.WriteLine($"    [{(policy.Shows(s.Key) ? "見" : "隠")}] {s.Text}{(policy.Shows(s.Key) ? "" : "  → " + (policy.Substitute(s) ?? "帯"))}");
            }
            var moved = names.Where(n => n.Value.Count > 1).ToList();
            renumbered += moved.Count;
            foreach (var n in moved) log.WriteLine($"  番号が変わった: {n.Key} {string.Join(" / ", n.Value)}");
            log.WriteLine($"{Path.GetFileName(dir)}: 最初の番号 {(names.Count > 0 ? names.Values.SelectMany(v => v).Min(v => int.Parse(v[3..])) : 0)}");
            tally[mode] = (tally.GetValueOrDefault(mode).L + leaks - l0, tally.GetValueOrDefault(mode).S + secrets - s0, tally.GetValueOrDefault(mode).V + pubShown - v0, tally.GetValueOrDefault(mode).P + pub - p0);
            }
        }
        foreach (var (k, v) in tally) log.WriteLine($"【{k}】 漏れ {v.L}/{v.S} 件  見せてよい文字の表示 {v.V}/{v.P} 件");
        log.WriteLine($"合計: 隠すべき文字 {secrets} 件中 漏れ {leaks} 件(うち OCR が読めなかったもの {unread} 件) / 見せてよい文字 {pub} 件中 {pubShown} 件を表示");
        log.WriteLine($"番号が変わった行: {renumbered} 件");
        log.WriteLine($"OCR が1文字も読めなかった場合の漏れ: {blindLeaks} 件");
        return leaks == 0 && blindLeaks == 0 && secrets > 0 ? 0 : 1;
    }

    /// <summary>元の画像の文字の線(背景と明るさが大きく違う画素)のうち、出力にもそのまま残っている割合。</summary>
    private static double KeptInk(Frame a, Frame o, Box b)
    {
        var (bg, _) = Composer.Colors(a, b);
        int ink = 0, kept = 0;
        for (int y = b.Y; y < b.Bottom; y++)
            for (int x = b.X; x < b.Right; x++)
            {
                int i = (y * a.W + x) * 4;
                int d = Math.Abs(a.Px[i] - (int)(bg & 255)) + Math.Abs(a.Px[i + 1] - (int)((bg >> 8) & 255)) + Math.Abs(a.Px[i + 2] - (int)((bg >> 16) & 255));
                if (d < 150) continue;
                ink++;
                if (Math.Abs(a.Px[i] - o.Px[i]) + Math.Abs(a.Px[i + 1] - o.Px[i + 1]) + Math.Abs(a.Px[i + 2] - o.Px[i + 2]) < 24 && !Flat(o, a, x, y, b)) kept++;
            }
        return ink == 0 ? 0 : (double)kept / ink;
    }

    /// <summary>出力が横に平らな一色(帯や背景)で、元はそうでない所か。色が偶然合っただけの画素を「残った」と数えないため。</summary>
    private static bool Flat(Frame o, Frame a, int x, int y, Box b)
    {
        int Run(Frame f)
        {
            int c = (y * f.W + x) * 4, n = 1;
            bool Same(int xx) { int i = (y * f.W + xx) * 4; return f.Px[i] == f.Px[c] && f.Px[i + 1] == f.Px[c + 1] && f.Px[i + 2] == f.Px[c + 2]; }
            for (int xx = x - 1; xx >= b.X && Same(xx); xx--) n++;
            for (int xx = x + 1; xx < b.Right && Same(xx); xx++) n++;
            return n;
        }
        int r = Run(o);
        return r >= Math.Min(24, b.W / 2) && r > Run(a) * 2;
    }

    private static Box ToBox(Item i) => new((int)i.X, (int)i.Y, (int)Math.Ceiling(i.W), (int)Math.Ceiling(i.H));
    private static List<Item> Items(string png) => JsonSerializer.Deserialize<List<Item>>(File.ReadAllText(Path.ChangeExtension(png, ".json")), J)!;

    private static Frame Load(string path)
    {
        var d = BitmapDecoder.Create(new Uri(Path.GetFullPath(path)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var c = new FormatConvertedBitmap(d.Frames[0], PixelFormats.Bgra32, null, 0);
        var px = new byte[c.PixelWidth * c.PixelHeight * 4];
        c.CopyPixels(px, c.PixelWidth * 4, 0);
        return new Frame(px, c.PixelWidth, c.PixelHeight);
    }

    private static void Save(Published p, string path)
    {
        var f = p.Frame;
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.DrawImage(BitmapSource.Create(f.W, f.H, 96, 96, PixelFormats.Bgra32, null, f.Px, f.W * 4), new Rect(0, 0, f.W, f.H));
            CaptionPainter.Draw(dc, p.Captions);
        }
        var rt = new RenderTargetBitmap(f.W, f.H, 96, 96, PixelFormats.Pbgra32);
        rt.Render(v);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rt));
        using var s = File.Create(path);
        enc.Save(s);
    }
}
