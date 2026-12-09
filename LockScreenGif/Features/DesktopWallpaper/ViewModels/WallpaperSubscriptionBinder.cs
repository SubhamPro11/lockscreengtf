using System;

namespace LockscreenGif.Features.DesktopWallpaper.ViewModels;

/// <summary>
/// Ensures symmetric, idempotent attach/detach of singleton event handlers
/// so unloaded or disposed ViewModels never leak or double-subscribe.
/// </summary>
internal sealed class WallpaperSubscriptionBinder : IDisposable
{
    private readonly Action _attach;
    private readonly Action _detach;
    private bool _isAttached;

    public WallpaperSubscriptionBinder(Action attach, Action detach)
    {
        _attach = attach;
        _detach = detach;
    }

    public bool IsAttached => _isAttached;

    public void Attach()
    {
        if (_isAttached)
        {
            return;
        }

        _isAttached = true;
        _attach();
    }

    public void Detach()
    {
        if (!_isAttached)
        {
            return;
        }

        _isAttached = false;
        _detach();
    }

    public void Dispose() => Detach();
}
