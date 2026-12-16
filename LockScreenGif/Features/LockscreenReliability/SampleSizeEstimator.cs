using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Models;
using LockscreenGif.Services;

namespace LockscreenGif.Features.LockscreenReliability;

public sealed class SampleSizeEstimator : IDisposable
{
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public void ScheduleEstimate(
        string videoPath,
        VideoFrameIndex frames,
        int startFrame,
        int endFrame,
        int totalFrameCount,
        int targetWidth,
        double targetFps,
        uint quality,
        Action<long> onEstimatedBytes,
        TimeSpan? debounce = null
    )
    {
        if (_disposed || string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath) || totalFrameCount <= 0 || endFrame <= startFrame)
        {
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        var delay = debounce ?? TimeSpan.FromMilliseconds(450);

        _ = Task.Run(
            async () =>
            {
                string? tempDir = null;
                try
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();

                    try
                    {
                        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                    }
                    catch { }

                    var sampleEndFrame = Math.Min(endFrame, startFrame + 6);
                    var extracted = await VideoFrameService
                        .ExportAsync(
                            videoPath,
                            frames,
                            startFrame,
                            sampleEndFrame,
                            targetWidth > 0 ? targetWidth : 0,
                            targetFps > 0 ? targetFps : 0.0,
                            _ => { },
                            ct
                        )
                        .ConfigureAwait(false);

                    tempDir = extracted.Directory;
                    ct.ThrowIfCancellationRequested();

                    var sampleFrames = extracted.Timestamps.Length;
                    if (sampleFrames <= 0)
                    {
                        return;
                    }

                    var duration = Math.Max(0.1, extracted.Timestamps[^1] - extracted.Timestamps[0]);
                    var gifPath = await GifSkiService
                        .CreateGif(extracted.Directory, _ => { }, extracted.Timestamps, duration, quality, ct)
                        .ConfigureAwait(false);

                    if (File.Exists(gifPath))
                    {
                        var sampleBytes = new FileInfo(gifPath).Length;
                        try
                        {
                            File.Delete(gifPath);
                        }
                        catch { }

                        var extrapolated = LockscreenQualityPresets.ExtrapolateEstimatedSizeBytes(
                            sampleBytes,
                            sampleFrames,
                            totalFrameCount
                        );
                        if (!ct.IsCancellationRequested && extrapolated > 0)
                        {
                            onEstimatedBytes(extrapolated);
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch
                {
                    // Fall back silently to heuristic estimate if sample encode fails.
                }
                finally
                {
                    if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
                    {
                        try
                        {
                            Directory.Delete(tempDir, recursive: true);
                        }
                        catch { }
                    }
                    try
                    {
                        Thread.CurrentThread.Priority = ThreadPriority.Normal;
                    }
                    catch { }
                }
            },
            ct
        );
    }

    public void Cancel() => _cts?.Cancel();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
