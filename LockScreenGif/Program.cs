using System;
using System.Linq;
using LockscreenGif.Features.DesktopWallpaper.Player;

namespace LockscreenGif;

/// <summary>
/// Application entry point allowing intercept of standalone wallpaper player mode.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        global::WinRT.ComWrappersSupport.InitializeComWrappers();

        if (args.Length > 0 && string.Equals(args[0], "--wallpaper-player", StringComparison.OrdinalIgnoreCase))
        {
            var playerArgs = args.Skip(1).ToArray();
            var playerThread = new global::System.Threading.Thread(() =>
            {
                try
                {
                    var hDesk = Features.DesktopWallpaper.Services.Native.DesktopNativeMethods.OpenDesktop("Default", 0, false, 0x01FF);
                    if (hDesk != 0)
                    {
                        Features.DesktopWallpaper.Services.Native.DesktopNativeMethods.SetThreadDesktop(hDesk);
                    }
                }
                catch { }

                var dispatcherController = global::Microsoft.UI.Dispatching.DispatcherQueueController.CreateOnCurrentThread();
                WallpaperPlayerProcess.Run(playerArgs);
            });
            playerThread.SetApartmentState(global::System.Threading.ApartmentState.STA);
            playerThread.Start();
            playerThread.Join();
            return;
        }

        // Single-instance check runs only for normal main-app launches (and --autostart).
        // Non-main launches (e.g. --wallpaper-player, helper, diagnostics, converters) are exempt.
        global::System.Threading.Mutex? singleInstanceMutex = null;
        global::System.Threading.EventWaitHandle? restoreEvent = null;
        global::System.Threading.ManualResetEventSlim? shutdownEvent = null;
        global::System.Threading.Thread? listenerThread = null;
        if (IsMainAppLaunch(args))
        {
            singleInstanceMutex = new global::System.Threading.Mutex(
                true,
                @"Local\LockscreenGif_MainApp_SingleInstance_Mutex",
                out var createdNew
            );
            restoreEvent = new global::System.Threading.EventWaitHandle(
                false,
                global::System.Threading.EventResetMode.AutoReset,
                @"Local\LockscreenGif_MainApp_RestoreEvent"
            );

            if (!createdNew)
            {
                try
                {
                    restoreEvent.Set();
                }
                catch { }
                restoreEvent.Dispose();
                singleInstanceMutex.Dispose();
                return;
            }

            shutdownEvent = new global::System.Threading.ManualResetEventSlim(false);
            var waitHandles = new global::System.Threading.WaitHandle[] { restoreEvent, shutdownEvent.WaitHandle };
            listenerThread = new global::System.Threading.Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        var signaled = global::System.Threading.WaitHandle.WaitAny(waitHandles);
                        if (signaled != 0)
                        {
                            break;
                        }

                        var dq = App.MainWindow?.DispatcherQueue;
                        dq?.TryEnqueue(() => Features.DesktopWallpaper.Services.System.WallpaperTrayService.RestoreMainWindow());
                    }
                    catch
                    {
                        break;
                    }
                }
            })
            {
                IsBackground = true,
                Name = "SingleInstanceRestoreListener",
            };
            listenerThread.Start();
        }

        try
        {
            global::Microsoft.UI.Xaml.Application.Start(
                (p) =>
                {
                    var context = new global::Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                        global::Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
                    );
                    global::System.Threading.SynchronizationContext.SetSynchronizationContext(context);
                    new App();
                }
            );
        }
        finally
        {
            try
            {
                shutdownEvent?.Set();
                listenerThread?.Join(500);
            }
            catch { }

            shutdownEvent?.Dispose();
            restoreEvent?.Dispose();
            if (singleInstanceMutex != null)
            {
                try
                {
                    singleInstanceMutex.ReleaseMutex();
                }
                catch { }
                global::System.GC.KeepAlive(singleInstanceMutex);
                singleInstanceMutex.Dispose();
            }
        }
    }

    private static bool IsMainAppLaunch(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--autostart", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (string.Equals(arg, "--delay", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length)
                {
                    i++;
                }
                continue;
            }
            return false;
        }
        return true;
    }
}
