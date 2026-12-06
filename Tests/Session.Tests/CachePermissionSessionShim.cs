using System;

namespace LockscreenGif.Services.Lockscreen;

// Minimal test shim for Session.Tests, which compiles Services/Diagnostics/*.cs directly
// without referencing the full WinUI app or Services/Lockscreen/*.
internal static class CachePermissionSession
{
#pragma warning disable CS0067
    public static event Action<string, string>? HelperLaunchObserved;
#pragma warning restore CS0067
}
