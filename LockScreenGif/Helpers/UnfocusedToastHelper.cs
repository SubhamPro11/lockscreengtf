using System.IO;
using System.Security;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.Theme;

namespace LockscreenGif.Helpers;

internal static class UnfocusedToastHelper
{
    public static void TryNotifyWhenUnfocused(string title, string body)
    {
        if (GlassFallbackManager.IsWindowActive)
        {
            return;
        }

        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");
        if (!new WindowStateStore(appData).Load().NotifyWhenUnfocused)
        {
            return;
        }

        try
        {
            var safeTitle = SecurityElement.Escape(title);
            var safeBody = SecurityElement.Escape(body);
            var payload =
                $"<toast><visual><binding template=\"ToastGeneric\"><text>{safeTitle}</text><text>{safeBody}</text></binding></visual></toast>";
            App.GetService<IAppNotificationService>().Show(payload);
        }
        catch { }
    }
}
