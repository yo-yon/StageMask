using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using StageView.Core;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace StageView.App;

/// <summary>モニター1台を Windows.Graphics.Capture で取り込み、いちばん新しい1枚だけを渡す。マウスカーソルは含めない。</summary>
internal sealed class ScreenSource : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _ready = new(0, 1);
    private readonly IDirect3DDevice _device;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private Direct3D11CaptureFrame? _latest;
    private SizeInt32 _size;
    private bool _disposed;
    public volatile bool Closed;

    public ScreenSource(IntPtr monitor)
    {
        _device = Direct3DHelper.CreateDevice();
        var item = CaptureItemHelper.CreateForMonitor(monitor) ?? throw new InvalidOperationException("モニターを取り込めません");
        _size = item.Size;
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _size);
        _pool.FrameArrived += Arrived;
        item.Closed += (_, _) => { Closed = true; Signal(); };
        _session = _pool.CreateCaptureSession(item);
        _session.IsCursorCaptureEnabled = false;
        _session.StartCapture();
    }

    private void Arrived(Direct3D11CaptureFramePool pool, object _)
    {
        var f = pool.TryGetNextFrame();
        if (f is null) return;
        lock (_gate)
        {
            if (_disposed) { f.Dispose(); return; }
            _latest?.Dispose();
            _latest = f;
        }
        Signal();
    }

    private void Signal() { lock (_ready) if (_ready.CurrentCount == 0) _ready.Release(); }

    /// <summary>新しい1枚を待つ。時間内に来なければ null。</summary>
    public async Task<(Frame Frame, long Ticks)?> NextAsync(int timeoutMs, CancellationToken ct)
    {
        if (!await _ready.WaitAsync(timeoutMs, ct).ConfigureAwait(false)) return null;
        Direct3D11CaptureFrame? f;
        lock (_gate) { f = _latest; _latest = null; }
        if (f is null) return null;
        using (f)
        {
            var c = f.ContentSize;
            using var bmp = await SoftwareBitmap.CreateCopyFromSurfaceAsync(f.Surface, BitmapAlphaMode.Ignore).AsTask(ct).ConfigureAwait(false);
            if (c.Width != _size.Width || c.Height != _size.Height)
            {
                // 解像度が変わった。大きさの合わない1枚は使わず、取り込み直す
                _size = c;
                _pool.Recreate(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, c);
                return null;
            }
            int w = bmp.PixelWidth, h = bmp.PixelHeight;
            var px = new byte[w * h * 4];
            bmp.CopyToBuffer(px.AsBuffer());
            return (new Frame(px, w, h), f.SystemRelativeTime.Ticks);
        }
    }

    public void Dispose()
    {
        lock (_gate) { _disposed = true; _latest?.Dispose(); _latest = null; }
        try { _session.Dispose(); } catch { }
        try { _pool.Dispose(); } catch { }
    }
}
