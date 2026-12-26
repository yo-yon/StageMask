using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using StageView.Core;

namespace StageView.App;

/// <summary>決めた内容の保存。画面に出た文字がそのまま入るため、Windows のデータ保護 API で暗号化する(同じ PC の同じユーザーだけが読める)。</summary>
internal static class ProfileStore
{
    private sealed class Data { public Entry[] Entries { get; set; } = Array.Empty<Entry>(); public ulong[] Icons { get; set; } = Array.Empty<ulong>(); public Dictionary<ulong, string[]> Lines { get; set; } = new(); }
    private static string PathName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StageView", "profile.bin");

    public static (Policy, IconMemory, LineMemory) Load()
    {
        var p = new Policy(); var i = new IconMemory(); var l = new LineMemory();
        try
        {
            if (File.Exists(PathName))
            {
                var d = JsonSerializer.Deserialize<Data>(ProtectedData.Unprotect(File.ReadAllBytes(PathName), null, DataProtectionScope.CurrentUser))!;
                foreach (var e in d.Entries) p.Set(e.Text, e.Decision, e.Alias);
                foreach (var h in d.Icons) i.Add(h);
                foreach (var (h, ks) in d.Lines) foreach (var k in ks) l.Add(h, k);
            }
        }
        catch { /* 読めなければ、何も許可していない状態から始める(安全側) */ }
        return (p, i, l);
    }

    public static void Save(Policy p, IconMemory i, LineMemory l)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            var d = new Data { Entries = p.Snapshot().Where(e => e.Decision != Decision.Undecided).ToArray(), Icons = i.Snapshot(), Lines = l.Snapshot().Where(x => x.Value.Any(k => p.DecisionOf(k) == Decision.Show)).ToDictionary(x => x.Key, x => x.Value) };
            File.WriteAllBytes(PathName, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(d), null, DataProtectionScope.CurrentUser));
        }
        catch { }
    }
}
