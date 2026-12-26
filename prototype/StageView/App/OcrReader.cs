using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using StageView.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace StageView.App;

/// <summary>Windows 標準の OCR(Windows.Media.Ocr)。画像は PC の外に出さない。</summary>
internal sealed class OcrReader
{
    private readonly OcrEngine? _engine;
    private byte[] _buf = Array.Empty<byte>();
    public string Language => _engine?.RecognizerLanguage.LanguageTag ?? "なし";
    public bool Available => _engine is not null;

    public OcrReader()
    {
        _engine = OcrEngine.TryCreateFromLanguage(new Language("ja")) ?? OcrEngine.TryCreateFromUserProfileLanguages();
    }

    public async Task<List<IReadOnlyList<Word>>> ReadAsync(Frame f, Box b)
    {
        if (_engine is null) throw new InvalidOperationException("OCR の言語パックが入っていません");
        int max = (int)OcrEngine.MaxImageDimension;
        // 小さい文字の読み落としを減らすため、入る大きさなら2倍にして読む
        int k = b.W * 2 <= max && b.H * 2 <= max ? 2 : 1;
        int w = b.W * k, h = b.H * k, need = w * h * 4;
        if (_buf.Length < need) _buf = new byte[need];
        var dst = _buf;
        Parallel.For(0, b.H, y =>
        {
            int si = ((b.Y + y) * f.W + b.X) * 4;
            if (k == 1) { Buffer.BlockCopy(f.Px, si, dst, y * w * 4, w * 4); return; }
            int nx = Math.Min(f.H - 1, b.Y + y + 1);
            int sj = (nx * f.W + b.X) * 4;
            for (int x = 0; x < b.W; x++)
            {
                int r = x + 1 < b.W ? 4 : 0;
                for (int c = 0; c < 4; c++)
                {
                    int p00 = f.Px[si + x * 4 + c], p10 = f.Px[si + x * 4 + r + c], p01 = f.Px[sj + x * 4 + c], p11 = f.Px[sj + x * 4 + r + c];
                    int d = (y * 2 * w + x * 2) * 4 + c;
                    dst[d] = (byte)p00;
                    dst[d + 4] = (byte)((p00 + p10) >> 1);
                    dst[d + w * 4] = (byte)((p00 + p01) >> 1);
                    dst[d + w * 4 + 4] = (byte)((p00 + p10 + p01 + p11) >> 2);
                }
            }
        });
        using var bmp = SoftwareBitmap.CreateCopyFromBuffer(dst.AsBuffer(0, need), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
        var res = await _engine.RecognizeAsync(bmp).AsTask().ConfigureAwait(false);
        var lines = new List<IReadOnlyList<Word>>();
        foreach (var l in res.Lines)
            lines.Add(l.Words.Select(o =>
            {
                var r = o.BoundingRect;
                int x0 = (int)Math.Floor(r.X / k), y0 = (int)Math.Floor(r.Y / k);
                int x1 = (int)Math.Ceiling((r.X + r.Width) / k), y1 = (int)Math.Ceiling((r.Y + r.Height) / k);
                return new Word(o.Text, new Box(b.X + x0, b.Y + y0, x1 - x0, y1 - y0));
            }).ToList());
        return lines;
    }
}
