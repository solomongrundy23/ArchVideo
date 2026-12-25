using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Windows.Storage.Streams;

namespace ArchVideo;

public sealed partial class MainWindow
{
    private CanvasBitmap? _transportBlurBitmap;
    private bool _transportBlurBusy;
    private DateTime _transportBlurLastCapture = DateTime.MinValue;
    private double _transportBlurLastTimeMs = -1;
    private int _transportBlurVersion;

    /// <summary>
    /// Keeps the blurred video backdrop behind the transport bar up to date while the bar is visible.
    /// libVLC renders into a SwapChainPanel, which compositor backdrop brushes don't sample, so the
    /// backdrop is built from small periodic libVLC snapshots rendered with Win2D.
    /// </summary>
    private void TickTransportBlur()
    {
        if (_transportBlurVersion < 0 || _transportBlurBusy || _isClosed) return;
        if (!_engine.HasMedia)
        {
            ClearTransportBlur();
            return;
        }
        if (TransportBar.Visibility != Visibility.Visible || TransportBar.Opacity <= 0) return;

        try
        {
            if (!TransportBlurCanvas.ReadyToDraw) return;
        }
        catch
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (_engine.IsPlaying)
        {
            // Live blur: ~10 updates per second are plenty for a heavily blurred, tinted strip.
            if (now - _transportBlurLastCapture < TimeSpan.FromMilliseconds(90)) return;
        }
        else
        {
            // Paused: refresh right after a seek or state change, otherwise only occasionally.
            var changed = Math.Abs(_engine.Time.TotalMilliseconds - _transportBlurLastTimeMs) > 150;
            if (!changed && now - _transportBlurLastCapture < TimeSpan.FromMilliseconds(1000)) return;
        }

        _transportBlurLastCapture = now;
        _ = CaptureTransportBlurAsync();
    }

    private async Task CaptureTransportBlurAsync()
    {
        if (_transportBlurBusy || _transportBlurVersion < 0 || _isClosed || !_engine.HasMedia) return;

        _transportBlurBusy = true;
        var version = ++_transportBlurVersion;
        var dir = Path.Combine(Path.GetTempPath(), "ArchVideo");
        var file = Path.Combine(dir, $"blur-{Environment.ProcessId}-{version}.png");

        try
        {
            Directory.CreateDirectory(dir);
            var takenMs = _engine.Time.TotalMilliseconds;
            if (!_engine.TakeSnapshot(file, 480)) return;

            // libVLC writes snapshots asynchronously; wait for the file to be complete.
            InMemoryRandomAccessStream? stream = null;
            long stableLength = -1;
            for (var i = 0; i < 24; i++)
            {
                await Task.Delay(16);
                if (_isClosed || version != _transportBlurVersion) return;

                try
                {
                    if (!File.Exists(file)) continue;
                    var length = new FileInfo(file).Length;
                    if (length <= 0 || length != stableLength)
                    {
                        stableLength = length;
                        continue;
                    }

                    var bytes = await File.ReadAllBytesAsync(file);
                    if (bytes.Length == 0) continue;

                    var mem = new InMemoryRandomAccessStream();
                    using (var writer = new DataWriter(mem.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(bytes);
                        await writer.StoreAsync();
                        await writer.FlushAsync();
                        writer.DetachStream();
                    }
                    mem.Seek(0);
                    stream = mem;
                    break;
                }
                catch
                {
                    // Snapshot may still be in flight; retry briefly.
                }
            }

            try { File.Delete(file); } catch { }
            if (stream == null || _isClosed || version != _transportBlurVersion) return;

            using (stream)
            {
                var bitmap = await CanvasBitmap.LoadAsync(TransportBlurCanvas, stream);
                if (_isClosed || version != _transportBlurVersion)
                {
                    bitmap.Dispose();
                    return;
                }

                var old = _transportBlurBitmap;
                _transportBlurBitmap = bitmap;
                _transportBlurLastTimeMs = takenMs;
                TransportBlurCanvas.Invalidate();
                old?.Dispose();
            }
        }
        catch
        {
            // Blur is best effort; the translucent tint remains.
        }
        finally
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
            _transportBlurBusy = false;
        }
    }

    private void TransportBlurCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var bitmap = _transportBlurBitmap;
        if (bitmap == null || _isClosed) return;

        try
        {
            var frameW = (double)bitmap.SizeInPixels.Width;
            var frameH = (double)bitmap.SizeInPixels.Height;
            if (frameW <= 0 || frameH <= 0) return;

            var areaW = VideoArea.ActualWidth;
            var areaH = VideoArea.ActualHeight;
            var barH = sender.ActualHeight;
            if (areaW <= 1 || areaH <= 1 || barH <= 1) return;

            // Mirror how libVLC fits the picture into the video area (uniform scale + centering).
            var aspect = ParseAspectRatio(_engine.AspectRatio);
            if (aspect <= 0) aspect = frameW / frameH;

            double dispW, dispH;
            if (areaW / areaH > aspect)
            {
                dispH = areaH;
                dispW = dispH * aspect;
            }
            else
            {
                dispW = areaW;
                dispH = dispW / aspect;
            }

            var offX = (areaW - dispW) / 2;
            var offY = (areaH - dispH) / 2;

            // The canvas covers only the transport bar at the bottom of the video area.
            var dest = new Windows.Foundation.Rect(offX, offY - (areaH - barH), dispW, dispH);
            var source = new Windows.Foundation.Rect(0, 0, frameW, frameH);
            var screenScale = Math.Max(0.01, dispW / frameW);
            var blurAmount = (float)Math.Clamp(24.0 / screenScale, 1.0, 80.0);

            using var effect = new GaussianBlurEffect
            {
                Source = bitmap,
                BlurAmount = blurAmount,
                BorderMode = EffectBorderMode.Hard,
                Optimization = EffectOptimization.Balanced,
            };
            args.DrawingSession.DrawImage(effect, dest, source);
        }
        catch
        {
            // Keep the tint-only fallback if drawing fails.
        }
    }

    private static double ParseAspectRatio(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        var parts = value.Split(':', '/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w) &&
            double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h) &&
            w > 0 && h > 0)
        {
            return w / h;
        }
        return 0;
    }

    private void ClearTransportBlur()
    {
        _transportBlurVersion++;
        var old = _transportBlurBitmap;
        _transportBlurBitmap = null;
        old?.Dispose();
        try { TransportBlurCanvas.Invalidate(); } catch { }
    }

    private void CleanupTransportBlur()
    {
        _transportBlurVersion = -1;
        _transportBlurBitmap?.Dispose();
        _transportBlurBitmap = null;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "ArchVideo");
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir, "blur-*.png")) File.Delete(file);
                Directory.Delete(dir);
            }
        }
        catch
        {
            // Temporary snapshots are best-effort cleanup.
        }
    }
}
