using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Features.DesktopWallpaper.Services.Native;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Renderers;

/// <summary>
/// Downloads and verifies the optional mpv wallpaper runtime on demand into
/// %LocalAppData%\LockscreenGif\runtime\mpv so the MSI stays ~94 MB.
/// Desktop Wallpaper only; never touches lockscreen files or caches.
/// </summary>
public static class MpvRuntimeDownloader
{
    private const string ReleaseApiUrl = "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest";
    private static readonly SemaphoreSlim _downloadGate = new(1, 1);

    public static string LocalRuntimeDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif", "runtime", "mpv");

    public static string LocalMpvExePath => Path.Combine(LocalRuntimeDirectory, "mpv.exe");

    public static bool IsDownloading { get; private set; }
    public static string? LastError { get; private set; }

    public static async Task<bool> EnsureInstalledAsync(
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken ct = default
    )
    {
        if (MpvWallpaperPlayer.IsAvailable())
        {
            LastError = null;
            progress?.Report((100.0, "mpv runtime is ready."));
            return true;
        }

        await _downloadGate.WaitAsync(ct);
        IsDownloading = true;
        LastError = null;

        var stagingDir = Path.Combine(LocalRuntimeDirectory, $"staging-{Guid.NewGuid():N}");
        try
        {
            if (MpvWallpaperPlayer.IsAvailable())
            {
                progress?.Report((100.0, "mpv runtime is ready."));
                return true;
            }

            Directory.CreateDirectory(LocalRuntimeDirectory);
            Directory.CreateDirectory(stagingDir);

            progress?.Report((2.0, "Checking latest mpv release..."));

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LockscreenGif-WallpaperRuntime");

            using var relResp = await http.GetAsync(ReleaseApiUrl, ct);
            relResp.EnsureSuccessStatusCode();
            var json = await relResp.Content.ReadAsStringAsync(ct);

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("GitHub release metadata did not contain any assets.");
            }

            string? assetName = null;
            string? downloadUrl = null;
            string? expectedSha256 = null;

            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var isMatch =
                    Regex.IsMatch(name, @"^mpv-x86_64-\d+.*\.7z$", RegexOptions.IgnoreCase)
                    && !name.Contains("v3", StringComparison.OrdinalIgnoreCase);
                if (!isMatch && downloadUrl == null)
                {
                    isMatch = Regex.IsMatch(name, @"^mpv-x86_64-.*\.7z$", RegexOptions.IgnoreCase);
                }
                else if (!isMatch)
                {
                    continue;
                }

                if (isMatch)
                {
                    assetName = name;
                    downloadUrl = asset.TryGetProperty("browser_download_url", out var uProp) ? uProp.GetString() : null;
                    if (asset.TryGetProperty("digest", out var dProp))
                    {
                        var digest = dProp.GetString();
                        if (!string.IsNullOrWhiteSpace(digest) && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        {
                            expectedSha256 = digest["sha256:".Length..].Trim();
                        }
                    }

                    if (!name.Contains("v3", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(assetName))
            {
                throw new InvalidOperationException("Could not find an x64 mpv archive in the latest release.");
            }

            var archivePath = Path.Combine(stagingDir, assetName + ".part");
            progress?.Report((5.0, $"Downloading {assetName}..."));

            using (var resp = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var totalBytes = resp.Content.Headers.ContentLength ?? -1L;

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    totalRead += read;
                    if (totalBytes > 0)
                    {
                        var pct = 5.0 + (80.0 * totalRead / totalBytes);
                        progress?.Report(
                            (pct, $"Downloading mpv ({totalRead / (1024.0 * 1024.0):F1} / {totalBytes / (1024.0 * 1024.0):F1} MB)...")
                        );
                    }
                }
            }

            var archiveInfo = new FileInfo(archivePath);
            if (!archiveInfo.Exists || archiveInfo.Length < 5 * 1024 * 1024)
            {
                throw new InvalidDataException("Downloaded mpv archive is incomplete or too small.");
            }

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                progress?.Report((87.0, "Verifying SHA-256 checksum..."));
                await using var hashStream = File.OpenRead(archivePath);
                var hashBytes = await SHA256.HashDataAsync(hashStream, ct);
                var actualSha256 = Convert.ToHexString(hashBytes);
                if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"SHA-256 mismatch for {assetName} (expected {expectedSha256}, got {actualSha256}).");
                }
            }

            progress?.Report((90.0, "Extracting mpv runtime..."));
            var extractDir = Path.Combine(stagingDir, "extracted");
            Directory.CreateDirectory(extractDir);
            await ExtractArchiveAsync(archivePath, extractDir, ct);

            var extractedExe = Directory.GetFiles(extractDir, "mpv.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(extractedExe) || new FileInfo(extractedExe).Length < 1024 * 1024)
            {
                throw new InvalidDataException("Extracted archive did not contain a valid mpv.exe.");
            }

            // Verify MZ PE header
            using (var peCheck = File.OpenRead(extractedExe))
            {
                Span<byte> mz = stackalloc byte[2];
                if (peCheck.Read(mz) != 2 || mz[0] != (byte)'M' || mz[1] != (byte)'Z')
                {
                    throw new InvalidDataException("Extracted mpv.exe is not a valid Windows executable.");
                }
            }

            File.Move(extractedExe, LocalMpvExePath, overwrite: true);
            foreach (var dll in Directory.GetFiles(Path.GetDirectoryName(extractedExe)!, "*.dll", SearchOption.TopDirectoryOnly))
            {
                var destDll = Path.Combine(LocalRuntimeDirectory, Path.GetFileName(dll));
                File.Move(dll, destDll, overwrite: true);
            }

            DesktopAttachHelper.LogAttach($"On-demand mpv runtime installed to {LocalMpvExePath}");
            progress?.Report((100.0, "mpv runtime installed."));
            return true;
        }
        catch (OperationCanceledException)
        {
            LastError = "mpv download was cancelled.";
            throw;
        }
        catch (Exception ex)
        {
            LastError = $"mpv download failed: {ex.Message} (using WebView2 fallback)";
            DesktopAttachHelper.LogAttach(LastError);
            progress?.Report((0.0, LastError));
            return false;
        }
        finally
        {
            IsDownloading = false;
            try
            {
                if (Directory.Exists(stagingDir))
                {
                    Directory.Delete(stagingDir, recursive: true);
                }
            }
            catch { }
            _downloadGate.Release();
        }
    }

    private static async Task ExtractArchiveAsync(string archivePath, string extractDir, CancellationToken ct)
    {
        var tarPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
        if (!File.Exists(tarPath))
        {
            tarPath = "tar.exe";
        }

        var psi = new ProcessStartInfo
        {
            FileName = tarPath,
            Arguments = $"-xf \"{archivePath}\" -C \"{extractDir}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start tar.exe for mpv extraction.");
        var stderr = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"tar.exe extraction failed (exit {proc.ExitCode}): {stderr.Trim()}");
        }
    }
}
