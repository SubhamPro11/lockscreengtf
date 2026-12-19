using System.Diagnostics;
using LockscreenGif.Core.Services.ImportDoctor;

static class ImportDoctorTests
{
    public static async Task RunAsync(string root, string vfrClip)
    {
        // 1. Mocked ffprobe JSON: normal SDR upright CFR
        const string normalJson = """
            {
              "streams": [
                {
                  "codec_type": "video",
                  "color_transfer": "bt709",
                  "color_primaries": "bt709",
                  "avg_frame_rate": "30/1",
                  "r_frame_rate": "30/1"
                }
              ]
            }
            """;
        var normalIssues = ImportDoctorProbeParser.ParseFfprobeJson(normalJson);
        Assert(!normalIssues.HasAnyIssue, "normal clip reports no issues");

        // 2. Mocked ffprobe JSON: HDR (smpte2084 + bt2020)
        const string hdrJson = """
            {
              "streams": [
                {
                  "codec_type": "video",
                  "color_transfer": "smpte2084",
                  "color_primaries": "bt2020",
                  "avg_frame_rate": "60/1",
                  "r_frame_rate": "60/1"
                }
              ]
            }
            """;
        var hdrIssues = ImportDoctorProbeParser.ParseFfprobeJson(hdrJson);
        Assert(hdrIssues.IsHdr && !hdrIssues.HasRotation && !hdrIssues.IsVariableFrameRate, "HDR smpte2084/bt2020 detected");

        // 3. Mocked ffprobe JSON: Rotation via side_data_list and via tags.rotate
        const string sideDataRotJson = """
            {
              "streams": [
                {
                  "codec_type": "video",
                  "avg_frame_rate": "30/1",
                  "r_frame_rate": "30/1",
                  "side_data_list": [{ "side_data_type": "Display Matrix", "rotation": -90 }]
                }
              ]
            }
            """;
        var rot1 = ImportDoctorProbeParser.ParseFfprobeJson(sideDataRotJson);
        Assert(rot1.HasRotation && rot1.RotationDegrees == 270, "display matrix rotation -90 normalized to 270");

        const string tagRotJson = """
            {
              "streams": [
                {
                  "codec_type": "video",
                  "avg_frame_rate": "30/1",
                  "r_frame_rate": "30/1",
                  "tags": { "rotate": "90" }
                }
              ]
            }
            """;
        var rot2 = ImportDoctorProbeParser.ParseFfprobeJson(tagRotJson);
        Assert(rot2.HasRotation && rot2.RotationDegrees == 90, "tag rotate 90 detected");

        // 4. Mocked ffprobe JSON: VFR (avg_frame_rate != r_frame_rate)
        const string vfrJson = """
            {
              "streams": [
                {
                  "codec_type": "video",
                  "avg_frame_rate": "24000/1001",
                  "r_frame_rate": "30/1"
                }
              ]
            }
            """;
        var vfrIssues = ImportDoctorProbeParser.ParseFfprobeJson(vfrJson);
        Assert(vfrIssues.IsVariableFrameRate && Math.Abs(vfrIssues.TargetCfrFps - 30.0) < 0.01, "VFR detected with target 30fps");

        // 5. Mocked runner: HDR supported vs HDR unavailable + user note formatting
        var dummyInput = Path.Combine(root, "doctor-dummy.mp4");
        await File.WriteAllBytesAsync(dummyInput, [1, 2, 3, 4]);
        var cacheSupported = Path.Combine(root, "doctor-cache-1");
        var runnerSupported = new FakeDoctorRunner(hdrJson, supportsHdrFilters: true);
        var doctorSupported = new ImportDoctorService("ffmpeg.exe", "ffprobe.exe", cacheSupported, runnerSupported);
        var hdrResult = await doctorSupported.ProcessAsync(dummyInput);
        Assert(
            hdrResult.WasModified
                && hdrResult.AppliedHdrToneMap
                && !hdrResult.HdrToneMapUnavailable
                && hdrResult.UserNote == "We adjusted this video: converted from HDR.",
            "HDR tone map applied and user note formatted"
        );
        Assert(
            runnerSupported.LastFfmpegArgs.Any(a =>
                a.Contains("zscale", StringComparison.Ordinal) && a.Contains("tonemap", StringComparison.Ordinal)
            ),
            "HDR FFmpeg command uses zscale and tonemap"
        );

        var cacheUnsupported = Path.Combine(root, "doctor-cache-2");
        var runnerUnsupported = new FakeDoctorRunner(hdrJson, supportsHdrFilters: false);
        var doctorUnsupported = new ImportDoctorService("ffmpeg.exe", "ffprobe.exe", cacheUnsupported, runnerUnsupported);
        var hdrUnavailableResult = await doctorUnsupported.ProcessAsync(dummyInput);
        Assert(
            !hdrUnavailableResult.WasModified
                && hdrUnavailableResult.HdrToneMapUnavailable
                && hdrUnavailableResult.UserNote == "HDR tone mapping is unavailable in this FFmpeg build.",
            "HDR reports unavailable when zscale/tonemap missing"
        );

        Assert(
            ImportDoctorService.BuildUserNote(true, true, true, false)
                == "We adjusted this video: rotated, converted from HDR, fixed frame rate.",
            "Combined user note lists only applied fixes"
        );

        // 6. Real sample clip test if ffprobe is present on PATH (rotated + VFR)
        var ffmpegExe = Path.Combine(AppContext.BaseDirectory, "Vendor", "FFMPEG", "ffmpeg.exe");
        var ffprobeExe = ImportDoctorService.ResolveFfprobePath(ffmpegExe);
        if (ffprobeExe is not null)
        {
            var rotatedClip = Path.Combine(root, "rotated-sample.mp4");
            await RunProcessAsync(
                ffmpegExe,
                [
                    "-y",
                    "-loglevel",
                    "error",
                    "-f",
                    "lavfi",
                    "-i",
                    "color=c=red:s=64x64:d=0.4:r=24",
                    "-metadata:s:v:0",
                    "rotate=90",
                    rotatedClip,
                ]
            );
            var realDoctor = new ImportDoctorService(ffmpegExe, ffprobeExe, Path.Combine(root, "doctor-real-cache"));
            var rotReal = await realDoctor.ProcessAsync(rotatedClip);
            Assert(
                rotReal.WasModified && rotReal.AppliedRotation && File.Exists(rotReal.OutputPath),
                "real rotated clip preprocessed upright"
            );

            var vfrReal = await realDoctor.ProcessAsync(vfrClip);
            Assert(File.Exists(vfrReal.OutputPath), "real VFR clip probed cleanly");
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
            throw new Exception($"ImportDoctor check failed: {label}");
        }
        Console.WriteLine($"PASS {label}");
    }

    private sealed class FakeDoctorRunner(string probeJson, bool supportsHdrFilters) : IImportDoctorRunner
    {
        public IReadOnlyList<string> LastFfmpegArgs { get; private set; } = [];

        public async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            CancellationToken ct
        )
        {
            if (fileName.Contains("ffprobe", StringComparison.OrdinalIgnoreCase))
            {
                return (0, probeJson, string.Empty);
            }

            if (arguments.Contains("-filters"))
            {
                var filters = supportsHdrFilters ? " .S. tonemap V->V\n .SC zscale V->V\n" : " .S. scale V->V\n";
                return (0, filters, string.Empty);
            }

            LastFfmpegArgs = arguments;
            var outPath = arguments[^1];
            await File.WriteAllBytesAsync(outPath, [0x00, 0x00, 0x00, 0x18], ct);
            return (0, string.Empty, string.Empty);
        }
    }
}
