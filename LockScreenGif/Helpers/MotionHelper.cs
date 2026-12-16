using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using LockscreenGif.Core.Features.Theme;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.System.Power;
using Windows.UI.ViewManagement;

namespace LockscreenGif.Helpers;

/// <summary>
/// Composition-layer transition helper respecting system Animation effects,
/// user Reduce Motion preference, Battery Saver, and window active state.
/// </summary>
internal static class MotionHelper
{
    private static readonly string ReduceMotionFlagPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LockscreenGif",
        "reduce-motion.flag"
    );

    private static readonly HashSet<Type> VisitedPages = [];
    private static AppOverrideMode _reduceMotionOverride = AppOverrideMode.System;

    public static void SetReduceMotionOverride(AppOverrideMode mode)
    {
        _reduceMotionOverride = mode;
    }

    public static bool IsReduceMotionEnabled
    {
        get
        {
            if (_reduceMotionOverride == AppOverrideMode.Enabled)
            {
                return true;
            }
            if (_reduceMotionOverride == AppOverrideMode.Disabled)
            {
                return false;
            }

            try
            {
                if (File.Exists(ReduceMotionFlagPath))
                {
                    return string.Equals(File.ReadAllText(ReduceMotionFlagPath).Trim(), "1", StringComparison.Ordinal);
                }
            }
            catch { }

            return !IsSystemAnimationsEnabled();
        }
        set
        {
            try
            {
                var dir = Path.GetDirectoryName(ReduceMotionFlagPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(ReduceMotionFlagPath, value ? "1" : "0");
            }
            catch { }
        }
    }

    public static bool IsSystemAnimationsEnabled()
    {
        try
        {
            return new UISettings().AnimationsEnabled;
        }
        catch
        {
            return true;
        }
    }

    public static bool ShouldAnimate()
    {
        if (!GlassFallbackManager.IsWindowActive || GlassFallbackManager.IsFallbackActive)
        {
            return false;
        }

        if (IsReduceMotionEnabled || !IsSystemAnimationsEnabled())
        {
            return false;
        }

        try
        {
            if (PowerManager.EnergySaverStatus == EnergySaverStatus.On)
            {
                return false;
            }
        }
        catch { }

        return true;
    }

    public static bool ShouldRunFirstVisitEntrance(Type pageType) => VisitedPages.Add(pageType);

    public static void AnimateEntrance(UIElement target, float slideX = 0f, float slideY = 0f, int durationMs = 200, int delayMs = 0)
    {
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(target, true);
            var visual = ElementCompositionPreview.GetElementVisual(target);

            if (!ShouldAnimate())
            {
                visual.StopAnimation("Opacity");
                visual.StopAnimation("Translation");
                visual.Opacity = 1f;
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                return;
            }

            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));
            var duration = TimeSpan.FromMilliseconds(Math.Clamp(durationMs, 120, 250));
            var delay = delayMs > 0 ? TimeSpan.FromMilliseconds(delayMs) : TimeSpan.Zero;

            var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
            opacityAnim.Duration = duration;
            opacityAnim.DelayTime = delay;
            opacityAnim.InsertKeyFrame(0f, 0f);
            opacityAnim.InsertKeyFrame(1f, 1f, ease);
            visual.Opacity = 0f;
            visual.StartAnimation("Opacity", opacityAnim);

            if (slideX != 0f || slideY != 0f)
            {
                var startOffset = new Vector3(slideX, slideY, 0f);
                var slideAnim = compositor.CreateVector3KeyFrameAnimation();
                slideAnim.Duration = duration;
                slideAnim.DelayTime = delay;
                slideAnim.InsertKeyFrame(0f, startOffset);
                slideAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
                visual.Properties.InsertVector3("Translation", startOffset);
                visual.StartAnimation("Translation", slideAnim);
            }
        }
        catch { }
    }

    public static void AnimateStaggerGroup(IReadOnlyList<UIElement?> items, int stepMs = 35, int durationMs = 180)
    {
        var count = Math.Min(items.Count, 4);
        for (var i = 0; i < count; i++)
        {
            if (items[i] is { } el)
            {
                AnimateEntrance(el, slideX: 0f, slideY: 12f, durationMs: durationMs, delayMs: i * stepMs);
            }
        }
    }

    public static void AnimateSwapFade(UIElement target, int durationMs = 130)
    {
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(target, true);
            var visual = ElementCompositionPreview.GetElementVisual(target);

            if (!ShouldAnimate())
            {
                visual.StopAnimation("Opacity");
                visual.StopAnimation("Translation");
                visual.Opacity = 1f;
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                return;
            }

            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));
            var duration = TimeSpan.FromMilliseconds(Math.Clamp(durationMs, 120, 250));

            var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
            opacityAnim.Duration = duration;
            opacityAnim.InsertKeyFrame(0f, 0.35f);
            opacityAnim.InsertKeyFrame(1f, 1f, ease);
            visual.StartAnimation("Opacity", opacityAnim);

            var slideAnim = compositor.CreateVector3KeyFrameAnimation();
            slideAnim.Duration = duration;
            slideAnim.InsertKeyFrame(0f, new Vector3(0f, 4f, 0f));
            slideAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
            visual.StartAnimation("Translation", slideAnim);
        }
        catch { }
    }

    public static void AnimateSuccessCheck(UIElement target, int durationMs = 200)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(target);

            if (!ShouldAnimate())
            {
                visual.StopAnimation("Opacity");
                visual.StopAnimation("Scale");
                visual.Opacity = 1f;
                visual.Scale = Vector3.One;
                return;
            }

            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));
            var duration = TimeSpan.FromMilliseconds(Math.Clamp(durationMs, 120, 250));

            var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
            opacityAnim.Duration = duration;
            opacityAnim.InsertKeyFrame(0f, 0f);
            opacityAnim.InsertKeyFrame(1f, 1f, ease);
            visual.StartAnimation("Opacity", opacityAnim);

            var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
            scaleAnim.Duration = duration;
            scaleAnim.InsertKeyFrame(0f, new Vector3(0.85f, 0.85f, 1f));
            scaleAnim.InsertKeyFrame(1f, Vector3.One, ease);
            visual.StartAnimation("Scale", scaleAnim);
        }
        catch { }
    }
}
