using System;
using System.IO;
using System.Threading.Tasks;
using LockscreenGif.Features.DesktopWallpaper.Services;
using LockscreenGif.Features.DesktopWallpaper.ViewModels;
using LockscreenGif.Helpers;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace LockscreenGif.Features.DesktopWallpaper.Views;

public sealed partial class DesktopWallpaperPage : Page
{
    public DesktopWallpaperViewModel ViewModel { get; }

    public DesktopWallpaperPage()
    {
        ViewModel = App.GetService<DesktopWallpaperViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.AttachSubscriptions();
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdatePrimaryButtonState();
        UpdateSamplingState(isVisible: true);
        if (App.MainWindow?.AppWindow != null)
        {
            App.MainWindow.AppWindow.Changed += MainWindow_Changed;
        }
        if (Helpers.MotionHelper.ShouldRunFirstVisitEntrance(typeof(DesktopWallpaperPage)))
        {
            Helpers.MotionHelper.AnimateStaggerGroup(LayoutRootGrid.Children.Cast<UIElement>().ToArray());
        }
    }

    private void PerfExpander_Expanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        DispatcherQueue.TryEnqueue(() => sender.StartBringIntoView());
    }

    private void StatusChipBorder_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
        {
            Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase.ShowAttachedFlyout(fe);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.DetachSubscriptions();
        if (App.MainWindow?.AppWindow != null)
        {
            App.MainWindow.AppWindow.Changed -= MainWindow_Changed;
        }
        UpdateSamplingState(isVisible: false);
    }

    private void MainWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        UpdateSamplingState(isVisible: IsLoaded);
    }

    private static void UpdateSamplingState(bool isVisible)
    {
        try
        {
            var isMinimized =
                App.MainWindow?.AppWindow?.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized;
            App.GetService<IWallpaperEngineService>().PerformanceMonitor.SetSamplingContext(isVisible, isMinimized);
        }
        catch { }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DesktopWallpaperViewModel.IsMediaLoaded))
        {
            UpdatePrimaryButtonState();
        }
        else if (e.PropertyName == nameof(DesktopWallpaperViewModel.StateBadgeText) && StatusChipBorder != null)
        {
            Helpers.MotionHelper.AnimateSwapFade(StatusChipBorder, 120);
        }
        else if (e.PropertyName == nameof(DesktopWallpaperViewModel.WallpaperTitle) && ActivePreviewBorder != null)
        {
            Helpers.MotionHelper.AnimateSwapFade(ActivePreviewBorder, 150);
        }
        else if (e.PropertyName == nameof(DesktopWallpaperViewModel.IsRunning) && ViewModel.IsRunning && StatusChipBorder != null)
        {
            Helpers.MotionHelper.AnimateSuccessCheck(StatusChipBorder, 200);
        }
    }

    private void UpdatePrimaryButtonState()
    {
        if (
            Application.Current.Resources.TryGetValue(
                ViewModel.IsMediaLoaded ? "MaterialFilledButtonLargeStyle" : "MaterialTonalButtonLargeStyle",
                out var applyStyle
            )
            && Application.Current.Resources.TryGetValue(
                ViewModel.IsMediaLoaded ? "MaterialTonalButtonLargeStyle" : "MaterialFilledButtonLargeStyle",
                out var chooseStyle
            )
        )
        {
            ApplyWallpaperButton.Style = (Style)applyStyle;
            ChooseFileButton.Style = (Style)chooseStyle;
        }
    }

    private async void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.Thumbnail,
                SuggestedStartLocation = PickerLocationId.VideosLibrary,
            };

            var hwnd = WindowNative.GetWindowHandle(App.MainWindow);
            InitializeWithWindow.Initialize(picker, hwnd);

            // Supported formats: mp4, webm, mkv, avi, mov, gif, animated webp, html, htm, png, jpg, jpeg, bmp
            picker.FileTypeFilter.Add(".mp4");
            picker.FileTypeFilter.Add(".webm");
            picker.FileTypeFilter.Add(".mkv");
            picker.FileTypeFilter.Add(".avi");
            picker.FileTypeFilter.Add(".mov");
            picker.FileTypeFilter.Add(".gif");
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".html");
            picker.FileTypeFilter.Add(".htm");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".bmp");

            if (ViewModel.AllowAdvancedExecutables)
            {
                picker.FileTypeFilter.Add(".exe");
            }

            var file = await picker.PickSingleFileAsync();
            if (file != null)
            {
                await ViewModel.LoadSourceAsync(file.Path);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("File picking failed", ex);
        }
    }

    private async void LoadUrl_Click(object sender, RoutedEventArgs e)
    {
        var text = UrlInputBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            ViewModel.UrlValidationMessage = "Enter a valid http://, https://, or local file path.";
            return;
        }

        // If user entered or pasted a local file path, don't prepend https://
        if (File.Exists(text) || Path.IsPathRooted(text) || text.Contains(@":\") || text.StartsWith(@"\\"))
        {
            ViewModel.UrlValidationMessage = null;
            await ViewModel.LoadSourceAsync(text);
            return;
        }

        if (
            !text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        )
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ViewModel.UrlValidationMessage = "That URL does not look valid. Use https://example.com or a local file path.";
            return;
        }

        ViewModel.UrlValidationMessage = null;
        await ViewModel.LoadSourceAsync(text);
    }

    private void DropTarget_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Drop media or web file to set as wallpaper";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = true;
        SetDropZoneHighlight(active: true);
    }

    private void DropTarget_DragLeave(object sender, DragEventArgs e)
    {
        SetDropZoneHighlight(active: false);
    }

    private void SetDropZoneHighlight(bool active)
    {
        var strokeKey = active ? "AccentBrush" : "GlassOutlineVariantBrush";
        if (DropTargetOutline != null && Application.Current.Resources.TryGetValue(strokeKey, out var strokeBrush))
        {
            DropTargetOutline.Stroke = (Brush)strokeBrush;
        }
        var bgKey = active ? "Surface2Brush" : "GlassStageSurfaceBrush";
        if (DropTargetCard != null && Application.Current.Resources.TryGetValue(bgKey, out var bgBrush))
        {
            DropTargetCard.Background = (Brush)bgBrush;
        }
    }

    private async void DropTarget_Drop(object sender, DragEventArgs e)
    {
        SetDropZoneHighlight(active: false);

        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            try
            {
                var items = await e.DataView.GetStorageItemsAsync();
                if (items.Count > 0 && items[0] is StorageFile file)
                {
                    await ViewModel.LoadSourceAsync(file.Path);
                }
                else
                {
                    ViewModel.ErrorMessage = "Please drop a supported video, GIF, image, or web file (folders cannot be used).";
                    ViewModel.HasError = true;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Drop failed", ex);
            }
        }
    }

    private async void AdvancedExeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch toggle)
        {
            return;
        }

        if (toggle.IsOn && !ViewModel.AllowAdvancedExecutables)
        {
            // Show security warning dialog
            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = "Security Notice: Executable Wallpapers",
                Content =
                    "Running third-party executables (.exe) as live desktop wallpapers executes native code with your current user privileges. Only run programs from trusted, verified developers.\n\nDo you want to enable this feature?",
                PrimaryButtonText = "Enable",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                ViewModel.AllowAdvancedExecutables = true;
            }
            else
            {
                toggle.IsOn = false;
                ViewModel.AllowAdvancedExecutables = false;
            }
        }
        else if (!toggle.IsOn && ViewModel.AllowAdvancedExecutables)
        {
            ViewModel.AllowAdvancedExecutables = false;
        }
    }

    private bool _draggingFocus;

    private void AppearanceSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _ = ViewModel.PersistAppearanceAsync();
    }

    private void ResetDim_Click(object sender, RoutedEventArgs e) => ViewModel.ResetDim();

    private void ResetSaturation_Click(object sender, RoutedEventArgs e) => ViewModel.ResetSaturation();

    private void ResetSpeed_Click(object sender, RoutedEventArgs e) => ViewModel.ResetSpeed();

    private void ResetFocus_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ResetFocus();
        UpdateFocusDotPosition();
    }

    private void ResetAllAppearance_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ResetAllAppearance();
        UpdateFocusDotPosition();
    }

    private void FocusPointPad_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is UIElement pad)
        {
            _draggingFocus = true;
            pad.CapturePointer(e.Pointer);
            UpdateFocusFromPointer(pad, e);
        }
    }

    private void FocusPointPad_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingFocus && sender is UIElement pad)
        {
            UpdateFocusFromPointer(pad, e);
        }
    }

    private void FocusPointPad_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingFocus && sender is UIElement pad)
        {
            _draggingFocus = false;
            pad.ReleasePointerCapture(e.Pointer);
            UpdateFocusFromPointer(pad, e);
            _ = ViewModel.PersistAppearanceAsync();
        }
    }

    private void FocusPointPad_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        const double step = 0.05;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Left:
                ViewModel.AppearanceFocusX -= step;
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Right:
                ViewModel.AppearanceFocusX += step;
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Up:
                ViewModel.AppearanceFocusY -= step;
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Down:
                ViewModel.AppearanceFocusY += step;
                e.Handled = true;
                break;
            default:
                return;
        }
        UpdateFocusDotPosition();
        _ = ViewModel.PersistAppearanceAsync();
    }

    private void UpdateFocusFromPointer(UIElement pad, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(pad).Position;
        var w = Math.Max(1.0, ((FrameworkElement)pad).ActualWidth);
        var h = Math.Max(1.0, ((FrameworkElement)pad).ActualHeight);
        ViewModel.AppearanceFocusX = Math.Clamp(pt.X / w, 0.0, 1.0);
        ViewModel.AppearanceFocusY = Math.Clamp(pt.Y / h, 0.0, 1.0);
        UpdateFocusDotPosition();
    }

    private void UpdateFocusDotPosition()
    {
        if (FocusPointDot is not null)
        {
            Canvas.SetLeft(FocusPointDot, Math.Clamp(ViewModel.AppearanceFocusX, 0.0, 1.0) * 160.0 - 7.0);
            Canvas.SetTop(FocusPointDot, Math.Clamp(ViewModel.AppearanceFocusY, 0.0, 1.0) * 90.0 - 7.0);
        }
    }
}
