using System.Diagnostics;
using LockscreenGif.Core.Services.Encoding;
using LockscreenGif.Core.Services.ImportDoctor;

static class EncodingAndCacheTests
{
    public static async Task RunAsync(string root)
    {
        // 1. Hardware encoder detection caches per app version & falls back on encode failure
        var probeFile = Path.Combine(root, "encoder-probe.json");
        var fakeRunner = new FakeEncoderRunner { FailNvencTest = true, FailQsvActualEncode = true };
        var detector = new HardwareEncoderDetector("ffmpeg.exe", "4.27.0", probeFile, fakeRunner);

        var detected = await detector.DetectEncoderAsync();
        Assert(detected == "h264_amf" || detected == "h264_qsv", "DetectEncoderAsync selects first passing test-encode candidate");
        Assert(detected == "h264_qsv", "NVENC failed test encode -> QSV selected");
        Assert(fakeRunner.TestEncodeCalls == 2, "Probed NVENC then QSV");

        // Second call with same app version reuses cached probe (0 additional test encodes)
        var detector2 = new HardwareEncoderDetector("ffmpeg.exe", "4.27.0", probeFile, fakeRunner);
        var detected2 = await detector2.DetectEncoderAsync();
        Assert(detected2 == "h264_qsv" && fakeRunner.TestEncodeCalls == 2, "Probe cached per app version");

        // Fallback when hardware encoder fails during actual encode
        string? fallbackLog = null;
        var encodeResult = await detector2.EncodeWithFallbackAsync(
            enc => ["-y", "-i", "in.mp4", "-c:v", enc, "-pix_fmt", "yuv420p", "out.mp4"],
            msg => fallbackLog = msg
        );
        Assert(
            encodeResult.Success
                && encodeResult.UsedEncoder == HardwareEncoderDetector.SoftwareEncoder
                && fallbackLog is not null
                && fallbackLog.Contains("h264_qsv", StringComparison.Ordinal),
            "Hardware encode failure falls back to libx264 and logs reason"
        );

        // 2. VideoResultCache: key, hit, miss (missing/0-byte/changed settings), and LRU eviction
        var cacheDir = Path.Combine(root, "result-cache-test");
        var now = new DateTime(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc);
        var cache = new VideoResultCache(cacheDir, maxBytes: 100, utcNow: () => now);

        var sampleIn = Path.Combine(root, "cache-in.bin");
        await File.WriteAllBytesAsync(sampleIn, [1, 2, 3, 4, 5]);
        var k1 = await VideoResultCache.ComputeCacheKeyAsync(sampleIn, "rot=90", "ffmpeg 7.0");
        var k2 = await VideoResultCache.ComputeCacheKeyAsync(sampleIn, "rot=180", "ffmpeg 7.0");
        var k3 = await VideoResultCache.ComputeCacheKeyAsync(sampleIn, "rot=90", "ffmpeg 7.1");
        Assert(k1 != k2 && k1 != k3, "Cache key changes on settings or FFmpeg version");

        // Miss when empty
        Assert(!cache.TryGet(k1, out _), "Cache miss when entry does not exist");

        // Miss when 0-byte file exists
        Directory.CreateDirectory(cacheDir);
        var zeroFile = Path.Combine(cacheDir, k1 + ".mp4");
        await File.WriteAllBytesAsync(zeroFile, []);
        Assert(!cache.TryGet(k1, out _) && !File.Exists(zeroFile), "Zero-byte cached file is rejected and deleted");

        // Put 3 entries (40 bytes each, max 100 -> oldest evicted; touch k1 so k2 is LRU!)
        var t1 = Path.Combine(root, "t1.tmp");
        await File.WriteAllBytesAsync(t1, new byte[40]);
        cache.Put(k1, t1);

        now = now.AddSeconds(10);
        var t2 = Path.Combine(root, "t2.tmp");
        await File.WriteAllBytesAsync(t2, new byte[40]);
        cache.Put(k2, t2);

        // Touch k1 so k2 becomes least recently used
        now = now.AddSeconds(10);
        Assert(cache.TryGet(k1, out var hitPath) && File.Exists(hitPath), "Cache hit returns valid file and updates LRU");

        now = now.AddSeconds(10);
        var t3 = Path.Combine(root, "t3.tmp");
        await File.WriteAllBytesAsync(t3, new byte[40]);
        cache.Put(k3, t3);

        Assert(!cache.TryGet(k2, out _), "LRU entry k2 was evicted when cache exceeded 100 bytes");
        Assert(cache.TryGet(k1, out _) && cache.TryGet(k3, out _), "MRU entries k1 and k3 retained after eviction");

        cache.Clear();
        Assert(cache.GetTotalSizeBytes() == 0, "Clear() empties result cache");

        // 3. Real local timing comparison (probe + uncached vs cached hit) using bundled ffmpeg.exe
        var ffmpegExe = Path.Combine(AppContext.BaseDirectory, "Vendor", "FFMPEG", "ffmpeg.exe");
        var ffprobeExe = ImportDoctorService.ResolveFfprobePath(ffmpegExe);
        if (File.Exists(ffmpegExe) && ffprobeExe is not null)
        {
            var realProbePath = Path.Combine(root, "real-encoder-probe.json");
            var realDetector = new HardwareEncoderDetector(ffmpegExe, "test", realProbePath);
            var swProbe = Stopwatch.StartNew();
            var realEncoder = await realDetector.DetectEncoderAsync();
            swProbe.Stop();

            var realCache = new VideoResultCache(Path.Combine(root, "real-result-cache"));
            var doctor = new ImportDoctorService(ffmpegExe, ffprobeExe, null, null, realDetector, realCache);
            var clip = Path.Combine(root, "bench-rot.mkv");
            await RunProcessAsync(
                ffmpegExe,
                ["-y", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=blue:s=320x240:d=1.0:r=24", "-metadata:s:v:0", "rotate=90", clip]
            );

            var swMiss = Stopwatch.StartNew();
            var r1 = await doctor.ProcessAsync(clip);
            swMiss.Stop();

            var swHit = Stopwatch.StartNew();
            var r2 = await doctor.ProcessAsync(clip);
            swHit.Stop();

            Assert(r1.WasModified && r2.WasModified && r1.OutputPath == r2.OutputPath, "Real clip uncached then cached hit");
            Console.WriteLine(
                $"BENCHMARK encoder={realEncoder} probeMs={swProbe.ElapsedMilliseconds} uncachedMs={swMiss.ElapsedMilliseconds} cachedHitMs={swHit.ElapsedMilliseconds}"
            );
        }
    }

    private static async Task RunProcessAsync(string exe, string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        using var proc = Process.Start(psi)!;
        await proc.WaitForExitAsync();
        Assert(proc.ExitCode == 0, $"{Path.GetFileName(exe)} exited with {proc.ExitCode}");
    }

    private static void Assert(bool condition, string label)
    {
        if (!condition)
        {
            throw new Exception($"EncodingAndCache check failed: {label}");
        }
        Console.WriteLine($"PASS {label}");
    }

    private sealed class FakeEncoderRunner : IImportDoctorRunner
    {
        public bool FailNvencTest { get; set; }
        public bool FailQsvActualEncode { get; set; }
        public int TestEncodeCalls { get; private set; }

        public Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            CancellationToken ct
        )
        {
            if (arguments.Contains("-version"))
            {
                return Task.FromResult((0, "ffmpeg version 7.1-test", string.Empty));
            }

            var isTestEncode = arguments.Contains("lavfi");
            var cvIdx = -1;
            for (int i = 0; i < arguments.Count - 1; i++)
            {
                if (arguments[i] == "-c:v")
                {
                    cvIdx = i;
                    break;
                }
            }
            var encoder = cvIdx >= 0 ? arguments[cvIdx + 1] : string.Empty;

            if (isTestEncode)
            {
                TestEncodeCalls++;
                if (FailNvencTest && encoder == "h264_nvenc")
                {
                    return Task.FromResult((1, string.Empty, "nvenc unavailable"));
                }
                return Task.FromResult((0, string.Empty, string.Empty));
            }

            if (FailQsvActualEncode && encoder == "h264_qsv")
            {
                return Task.FromResult((1, string.Empty, "qsv runtime failure"));
            }

            return Task.FromResult((0, string.Empty, string.Empty));
        }
    }
}
