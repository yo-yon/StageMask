using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using StageView.Core;

namespace StageView.App;

/// <summary>操作画面を実際に開いて動かす試験。設定は一時フォルダーに保存し、利用者の設定には触れない。</summary>
internal static class UiTest
{
    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        using var log = new StreamWriter(Path.Combine(output, "ui.txt"), false, Encoding.UTF8) { AutoFlush = true };
        ProfileStore.Folder = Path.Combine(Path.GetTempPath(), "StageViewTest" + Guid.NewGuid().ToString("N"));
        int bad = 0;
        void E(string what, bool ok) { if (!ok) bad++; log.WriteLine((ok ? "ok  " : "NG  ") + what); }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { bad++; log.WriteLine("NG  例外: " + e.Exception); e.Handled = true; };
        app.Startup += async (_, _) =>
        {
            try
            {
                var w = new ControlWindow(); w.Show();
                w.MemoText = "サンプル商事 = A社\n営業"; w.ApplyMemo();
                E("メモが反映される", !w.Policy.Shows("サンプル商事") && w.Policy.Memo.Terms.Count == 2);
                w.Policy.Note("保存", true); w.Policy.Note("サンプル商事の見積", true); w.Policy.Note("株式会社サンプ", true);
                var c = w.BuildConfirm(); c.Show();
                E("確認画面に、見せる文字だけが出る", c.Count == 2);
                c.Close();
                E("保存と読み込み", ProfileStore.Load() is var p && p.Error is null && p.Policy.Memo.Source.StartsWith("サンプル商事"));
                E("保存した内容は暗号化されている", !Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(ProfileStore.Folder, "profile.bin"))).Contains("Memo"));
                foreach (var live in new[] { false, true })
                {
                    int before = w.ShownCount;
                    w.Start(live);
                    for (int i = 0; i < 100 && w.ShownCount == before; i++) await Task.Delay(100);
                    log.WriteLine($"    {(live ? "本番" : "リハーサル")}: {w.ShownCount - before} 枚表示 / {w.StatusText.Replace("\n", " ")}");
                    E((live ? "本番" : "リハーサル") + "で映像が出る", w.ShownCount > before);
                    if (live) { int seen = w.Policy.Snapshot().Count(e => e.Seen); await Task.Delay(500); E("本番中に「見た文字」が増えない", w.Policy.Snapshot().Count(e => e.Seen) == seen); }
                    w.Stop(); await w.LoopTask;
                }
                File.WriteAllBytes(Path.Combine(ProfileStore.Folder, "profile.bin"), new byte[] { 1, 2, 3 });
                E("壊れた設定を知らせる", ProfileStore.Load().Error is not null);
            }
            catch (Exception ex) { bad++; log.WriteLine("NG  例外: " + ex); }
            try { Directory.Delete(ProfileStore.Folder, true); } catch { }
            log.WriteLine(bad == 0 ? "すべて合格" : $"不合格 {bad} 件");
            app.Shutdown(bad == 0 ? 0 : 1);
        };
        return app.Run();
    }
}
