using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services.Media;
using LockscreenGif.Features.DesktopWallpaper.Services.Native;
using Microsoft.Web.WebView2.Core;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Renderers;

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
internal delegate int CreateDesktopWindowTargetDelegate(
    nint thisPtr,
    nint hwndTarget,
    [MarshalAs(UnmanagedType.Bool)] bool isTopmost,
    out nint result
);

[StructLayout(LayoutKind.Sequential)]
internal struct WindowsDispatcherQueueOptions
{
    public int dwSize;
    public int threadType;
    public int apartmentType;
}

/// <summary>
/// Renderer using Microsoft Edge WebView2 (Chromium) for high-performance rendering of
/// web wallpapers, WebGL/shaders, HTML5 videos (MP4, WebM, animated WebP/GIF), and images.
/// </summary>
public sealed class WebView2WallpaperRenderer : IWallpaperRenderer
{
    private static readonly string UserDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LockscreenGif",
        "WallpaperWebView2Data"
    );

    private static CoreWebView2Environment? _sharedEnvironment;
    private static readonly global::System.Threading.SemaphoreSlim _envLock = new(1, 1);

    private CoreWebView2Environment? _environment;
    private CoreWebView2Controller? _controller;
    private nint _hostHwnd;
    private bool _isPlaying;
    private bool _isSuspended;
    private WallpaperItem? _currentItem;
    private bool _isDisposed;

    public bool IsPlaying => _isPlaying;
    public nint ContentHwnd => _hostHwnd;
    public event Action<CoreWebView2ProcessFailedEventArgs>? ProcessFailed;

    [DllImport("CoreMessaging.dll", SetLastError = true)]
    private static extern int CreateDispatcherQueueController(WindowsDispatcherQueueOptions options, out nint dispatcherQueueController);

    private static void EnsureWindowsDispatcherQueue()
    {
        try
        {
            if (Windows.System.DispatcherQueue.GetForCurrentThread() != null)
            {
                return;
            }

            var options = new WindowsDispatcherQueueOptions
            {
                dwSize = Marshal.SizeOf(typeof(WindowsDispatcherQueueOptions)),
                threadType = 2, // DQTYPE_THREAD_CURRENT
                apartmentType = 2, // DQTAT_COM_STA
            };

            CreateDispatcherQueueController(options, out _);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DEBUG-BRIDGE] Failed to create DispatcherQueueController: {ex.Message}");
        }
    }

    public async Task InitializeAsync(nint hostHwnd, int left, int top, int width, int height)
    {
        _hostHwnd = hostHwnd;

        Directory.CreateDirectory(UserDataFolder);

        await _envLock.WaitAsync();
        try
        {
            if (_sharedEnvironment is null)
            {
                var options = new CoreWebView2EnvironmentOptions
                {
                    AdditionalBrowserArguments =
                        "--autoplay-policy=no-user-gesture-required --enable-features=VaapiVideoDecoder,D3D11VideoDecoder --disable-features=UseChromeOSDirectVideoDecoder --ignore-gpu-blocklist",
                };
                _sharedEnvironment = await CoreWebView2Environment.CreateWithOptionsAsync(null, UserDataFolder, options);
            }
            _environment = _sharedEnvironment;
        }
        finally
        {
            _envLock.Release();
        }

        // Bind WebView2 directly to the plain Win32 HWND (avoids DesktopWindowTarget composition black screen on 24H2/26H2)
        EnsureWindowsDispatcherQueue();
        var winRef = CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)hostHwnd);
        _controller = await _environment.CreateCoreWebView2ControllerAsync(winRef);

        _controller.DefaultBackgroundColor = Windows.UI.Color.FromArgb(255, 24, 24, 24);
        _controller.Bounds = new Windows.Foundation.Rect(0, 0, Math.Max(1, width), Math.Max(1, height));
        _controller.IsVisible = true;

        var settings = _controller.CoreWebView2.Settings;
        settings.IsScriptEnabled = true;
        settings.AreDefaultContextMenusEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsWebMessageEnabled = true;

        _controller.CoreWebView2.ProcessFailed += (_, args) =>
        {
            DesktopAttachHelper.LogAttach(
                $"WebView2 ProcessFailed: kind={args.ProcessFailedKind}, reason={args.Reason}, exitCode={args.ExitCode}"
            );
            ProcessFailed?.Invoke(args);
        };

        _controller.CoreWebView2.WebMessageReceived += (_, args) =>
        {
            try
            {
                var msg = args.TryGetWebMessageAsString();
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    DesktopAttachHelper.LogAttach($"WebView2 video event: {msg}");
                }
            }
            catch { }
        };

        // Sandboxing: Prevent web wallpapers from opening popup windows or hijacking desktop focus
        _controller.CoreWebView2.NewWindowRequested += (s, args) => args.Handled = true;

        // Sandboxing: Prevent web wallpapers from initiating background file downloads
        _controller.CoreWebView2.DownloadStarting += (s, args) =>
        {
            args.Cancel = true;
            args.Handled = true;
        };
    }

    public async Task LoadAsync(WallpaperItem item)
    {
        if (_controller == null)
        {
            throw new InvalidOperationException("WebView2 controller not initialized.");
        }

        _currentItem = item;
        var source = item.SourcePathOrUrl;
        var navTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNavCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            navTcs.TrySetResult(args.IsSuccess);
        }
        _controller.CoreWebView2.NavigationCompleted += OnNavCompleted;
        try
        {
            if (item.Type == WallpaperType.Web)
            {
                if (
                    source.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                )
                {
                    _controller.CoreWebView2.Navigate(source);
                }
                else if (File.Exists(source))
                {
                    var folder = Path.GetDirectoryName(Path.GetFullPath(source)) ?? string.Empty;
                    var fileName = Path.GetFileName(source);
                    var encodedFileName = Uri.EscapeDataString(fileName);

                    _controller.CoreWebView2.SetVirtualHostNameToFolderMapping(
                        "wallpaper.local",
                        folder,
                        CoreWebView2HostResourceAccessKind.Allow
                    );

                    _controller.CoreWebView2.Navigate($"https://wallpaper.local/{encodedFileName}");
                }
                else
                {
                    throw new FileNotFoundException($"Web wallpaper file not found: {source}");
                }
            }
            else if (item.Type == WallpaperType.Image)
            {
                if (!File.Exists(source))
                {
                    throw new FileNotFoundException($"Image wallpaper file not found: {source}");
                }

                var folder = Path.GetDirectoryName(Path.GetFullPath(source)) ?? string.Empty;
                var fileName = Path.GetFileName(source);
                var encodedFileName = Uri.EscapeDataString(fileName);

                _controller.CoreWebView2.SetVirtualHostNameToFolderMapping("image.local", folder, CoreWebView2HostResourceAccessKind.Allow);

                var fitCss = GetFitCss(item.FitMode);
                var html = $$"""
                    <!DOCTYPE html>
                    <html>
                    <head>
                      <meta charset="utf-8">
                      <style>
                        * { margin: 0; padding: 0; box-sizing: border-box; overflow: hidden; }
                        html, body { width: 100%; height: 100%; background: #000; }
                        img {
                          width: 100vw;
                          height: 100vh;
                          object-fit: {{fitCss}};
                          display: block;
                        }
                      </style>
                    </head>
                    <body>
                      <img id="media" src="https://image.local/{{encodedFileName}}" alt="Wallpaper" />
                      <script>
                        window.setFitMode = function(mode) {
                          const media = document.getElementById('media');
                          if (!media) return;
                          if (mode === 'Fill') media.style.objectFit = 'cover';
                          else if (mode === 'Fit') media.style.objectFit = 'contain';
                          else if (mode === 'Stretch') media.style.objectFit = 'fill';
                          else media.style.objectFit = 'none';
                        };
                      </script>
                    </body>
                    </html>
                    """;

                _controller.CoreWebView2.NavigateToString(html);
            }
            else // WallpaperType.Video (mp4, webm, mkv, avi, mov)
            {
                var playbackSource = await WallpaperMediaHelper.PrepareMediaForPlaybackAsync(source);
                if (!File.Exists(playbackSource))
                {
                    throw new FileNotFoundException($"Media file not found: {playbackSource}");
                }

                var folder = Path.GetDirectoryName(Path.GetFullPath(playbackSource)) ?? string.Empty;
                var fileName = Path.GetFileName(playbackSource);
                var encodedFileName = Uri.EscapeDataString(fileName);

                _controller.CoreWebView2.SetVirtualHostNameToFolderMapping("video.local", folder, CoreWebView2HostResourceAccessKind.Allow);

                var fitCss = GetFitCss(item.FitMode);
                var isMutedAttr = item.IsMuted ? "muted" : string.Empty;
                var isLoopAttr = item.Loop ? "loop" : string.Empty;
                var volumeVal = item.Volume.ToString("F2", CultureInfo.InvariantCulture);
                var speedVal = item.PlaybackSpeed.ToString("F2", CultureInfo.InvariantCulture);

                var html = $$"""
                    <!DOCTYPE html>
                    <html>
                    <head>
                      <meta charset="utf-8">
                      <style>
                        * { margin: 0; padding: 0; box-sizing: border-box; overflow: hidden; }
                        html, body { width: 100%; height: 100%; background: #000; }
                        video {
                          width: 100vw;
                          height: 100vh;
                          object-fit: {{fitCss}};
                          display: block;
                        }
                      </style>
                    </head>
                    <body>
                      <video id="media" src="https://video.local/{{encodedFileName}}" autoplay {{isLoopAttr}} {{isMutedAttr}} playsinline></video>
                      <script>
                        const media = document.getElementById('media');
                        window.__hostPaused = false;
                        const loopEnabled = {{(item.Loop ? "true" : "false")}};
                        let lastRecoveryMs = 0;
                        function postVideoEvent(evt, detail) {
                          try {
                            if (window.chrome && window.chrome.webview) {
                              window.chrome.webview.postMessage(detail ? (evt + ': ' + detail) : evt);
                            }
                          } catch (_) {}
                        }
                        function recoverPlayback(reason) {
                          if (!media) return;
                          const now = Date.now();
                          if (now - lastRecoveryMs < 1500) return;
                          lastRecoveryMs = now;
                          const src = media.currentSrc || media.src;
                          if (src) {
                            media.src = src;
                            media.load();
                          }
                          media.play().catch(function(e) { postVideoEvent('recovery_play_failed', reason + ' ' + e); });
                        }
                        if (media) {
                          media.volume = {{volumeVal}};
                          media.playbackRate = {{speedVal}};
                          media.addEventListener('error', function() {
                            const code = media.error ? media.error.code : 'unknown';
                            postVideoEvent('error', 'code=' + code);
                            recoverPlayback('error');
                          });
                          media.addEventListener('stalled', function() {
                            postVideoEvent('stalled', 'readyState=' + media.readyState);
                            recoverPlayback('stalled');
                          });
                          media.addEventListener('waiting', function() {
                            postVideoEvent('waiting', 'readyState=' + media.readyState);
                          });
                          media.addEventListener('ended', function() {
                            postVideoEvent('ended', 'loop=' + loopEnabled);
                            if (loopEnabled && !window.__hostPaused) {
                              media.currentTime = 0;
                              media.play().catch(function() {});
                            }
                          });
                          media.addEventListener('pause', function() {
                            if (!window.__hostPaused && loopEnabled && !media.ended) {
                              postVideoEvent('unexpected_pause', 't=' + media.currentTime.toFixed(2));
                              media.play().catch(function() {});
                            }
                          });
                          media.play().catch(function(e) { console.warn('Autoplay error:', e); });
                        }

                        window.setVolume = function(v) { if (media) media.volume = v; };
                        window.setMuted = function(m) { if (media) media.muted = m; };
                        window.setPlaybackRate = function(r) { if (media) media.playbackRate = r; };
                        window.setFitMode = function(mode) {
                          if (!media) return;
                          if (mode === 'Fill') media.style.objectFit = 'cover';
                          else if (mode === 'Fit') media.style.objectFit = 'contain';
                          else if (mode === 'Stretch') media.style.objectFit = 'fill';
                          else media.style.objectFit = 'none';
                        };
                        window.playMedia = function() { window.__hostPaused = false; if (media && media.play) media.play().catch(function() {}); };
                        window.pauseMedia = function() { window.__hostPaused = true; if (media && media.pause) media.pause(); };
                        window.getPlaybackState = function() {
                          if (!media) return null;
                          return { currentTime: media.currentTime || 0, paused: !!media.paused };
                        };
                      </script>
                    </body>
                    </html>
                    """;

                _controller.CoreWebView2.NavigateToString(html);
            }

            await Task.WhenAny(navTcs.Task, Task.Delay(5000));
        }
        finally
        {
            _controller.CoreWebView2.NavigationCompleted -= OnNavCompleted;
        }

        _isPlaying = true;
    }

    public Task SetBoundsAsync(int left, int top, int width, int height)
    {
        if (_controller != null)
        {
            var w = Math.Max(1, width);
            var h = Math.Max(1, height);
            _controller.Bounds = new Windows.Foundation.Rect(0, 0, w, h);
            DesktopAttachHelper.LogAttach($"Bounds applied=(0,0,{w},{h})");
        }
        return Task.CompletedTask;
    }

    public async Task PauseAsync()
    {
        if (_controller != null)
        {
            _isPlaying = false;
            try
            {
                await _controller.CoreWebView2.ExecuteScriptAsync("if (window.pauseMedia) { window.pauseMedia(); }");
            }
            catch
            {
                // Best effort
            }

            try
            {
                _controller.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                _controller.IsVisible = false;
                _isSuspended = await _controller.CoreWebView2.TrySuspendAsync();
                DesktopAttachHelper.LogAttach($"Pause: media paused, webview suspended={_isSuspended}");
            }
            catch
            {
                _isSuspended = false;
            }
        }
    }

    public async Task ResumeAsync()
    {
        if (_controller != null)
        {
            _isPlaying = true;
            try
            {
                _controller.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                if (_isSuspended)
                {
                    _controller.CoreWebView2.Resume();
                    _isSuspended = false;
                }
                _controller.IsVisible = true;
                await _controller.CoreWebView2.ExecuteScriptAsync("if (window.playMedia) { window.playMedia(); }");
            }
            catch
            {
                // Best effort
            }
        }
    }

    public async Task SetVolumeAsync(double volume)
    {
        if (_controller != null)
        {
            var clamped = Math.Clamp(volume, 0.0, 1.0);
            try
            {
                var script = $"if (window.setVolume) {{ window.setVolume({clamped.ToString(CultureInfo.InvariantCulture)}); }}";
                await _controller.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch
            {
                // Best effort
            }
        }
    }

    public async Task SetMutedAsync(bool muted)
    {
        if (_controller != null)
        {
            try
            {
                var script = $"if (window.setMuted) {{ window.setMuted({(muted ? "true" : "false")}); }}";
                await _controller.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch
            {
                // Best effort
            }
        }
    }

    public async Task SetPlaybackRateAsync(double rate)
    {
        if (_controller != null)
        {
            var clamped = Math.Clamp(rate, 0.25, 4.0);
            try
            {
                var script = $"if (window.setPlaybackRate) {{ window.setPlaybackRate({clamped.ToString(CultureInfo.InvariantCulture)}); }}";
                await _controller.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch
            {
                // Best effort
            }
        }
    }

    public async Task SetFitModeAsync(WallpaperFitMode fitMode)
    {
        if (_controller != null)
        {
            try
            {
                var script = $"if (window.setFitMode) {{ window.setFitMode(\"{fitMode}\"); }}";
                await _controller.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch
            {
                // Best effort
            }
        }
    }

    public async Task SetAppearanceAsync(WallpaperAppearance appearance)
    {
        if (_controller == null)
        {
            return;
        }

        var a = (appearance ?? WallpaperAppearance.Default).Clamped();
        var filterCss = a.ToWebViewFilterCss();
        var objPosCss = a.ToWebViewObjectPositionCss();
        var speedStr = a.Speed.ToString("F2", CultureInfo.InvariantCulture);

        try
        {
            var script =
                $"(function(){{var el=document.querySelector('video,img');if(el){{el.style.filter='{filterCss}';el.style.objectPosition='{objPosCss}';if(typeof el.playbackRate==='number'){{el.playbackRate={speedStr};}}}}}})();";
            await _controller.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch
        {
            // Best effort
        }
    }

    public async Task<(double CurrentTime, bool Paused)?> GetVideoHeartbeatStateAsync()
    {
        if (_controller?.CoreWebView2 == null)
        {
            return null;
        }

        try
        {
            var raw = await _controller.CoreWebView2.ExecuteScriptAsync("window.getPlaybackState ? window.getPlaybackState() : null");
            if (string.IsNullOrWhiteSpace(raw) || raw == "null")
            {
                return null;
            }

            using var doc = global::System.Text.Json.JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == global::System.Text.Json.JsonValueKind.Object)
            {
                var t = doc.RootElement.TryGetProperty("currentTime", out var ct) ? ct.GetDouble() : 0.0;
                var p = doc.RootElement.TryGetProperty("paused", out var ps) && ps.GetBoolean();
                return (t, p);
            }
        }
        catch { }

        return null;
    }

    public Task PostWebMessageAsJsonAsync(string json)
    {
        if (_controller != null)
        {
            try
            {
                _controller.CoreWebView2.PostWebMessageAsJson(json);
            }
            catch
            {
                // Best effort
            }
        }
        return Task.CompletedTask;
    }

    public Task CloseAsync()
    {
        _isPlaying = false;
        if (_controller != null)
        {
            _controller.Close();
            _controller = null;
        }
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        await CloseAsync();
    }

    private static string GetFitCss(WallpaperFitMode mode) =>
        mode switch
        {
            WallpaperFitMode.Fit => "contain",
            WallpaperFitMode.Stretch => "fill",
            WallpaperFitMode.Center => "none",
            _ => "cover",
        };
}
