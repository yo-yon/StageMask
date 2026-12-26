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
    private sealed class Data
    {
        public Entry[] Entries { get; set; } = Array.Empty<Entry>();
        public ulong[] Icons { get; set; } = Array.Empty<ulong>();
        public Dictionary<ulong, string> Lines { get; set; } = new();
        public string Memo { get; set; } = "";
        public bool Strict { get; set; }
    }

    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StageView");
    private static string PathName => Path.Combine(Folder, "profile.bin");

    /// <returns>読めなかったときは Error に理由が入る。何も許可していない状態から始まるが、メモも空になるので、必ず人に知らせること。</returns>
    public static (Policy Policy, IconMemory Icons, LineMemory Lines, string? Error) Load()
    {
        try
        {
            var p = new Policy(); var i = new IconMemory(); var l = new LineMemory();
            if (File.Exists(PathName))
            {
                var d = JsonSerializer.Deserialize<Data>(ProtectedData.Unprotect(File.ReadAllBytes(PathName), null, DataProtectionScope.CurrentUser))!;
                foreach (var e in d.Entries) p.Restore(e);
                foreach (var h in d.Icons) i.Add(h);
                foreach (var (h, t) in d.Lines) l.Add(h, t, true);
                p.Memo = new Memo(d.Memo); p.Strict = d.Strict;
            }
            return (p, i, l, null);
        }
        catch (Exception ex)
        {
            try { File.Copy(PathName, PathName + ".bad", true); } catch { }
            return (new Policy(), new IconMemory(), new LineMemory(), ex.Message);
        }
    }

    /// <returns>保存できなければ理由。</returns>
    public static string? Save(Policy p, IconMemory i, LineMemory l)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var d = new Data
            {
                Entries = p.Snapshot().Where(e => e.Decision != Decision.Undecided || e.Seen).ToArray(),
                Icons = i.Snapshot(),
                Lines = l.Snapshot().Where(x => p.IsSeen(TextKey.Of(x.Value)) || p.Shows(TextKey.Of(x.Value))).ToDictionary(x => x.Key, x => x.Value),
                Memo = p.Memo.Source, Strict = p.Strict,
            };
            var tmp = PathName + ".tmp";
            File.WriteAllBytes(tmp, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(d), null, DataProtectionScope.CurrentUser));
            File.Move(tmp, PathName, true);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }
}
