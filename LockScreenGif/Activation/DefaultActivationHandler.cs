using System.IO;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.Theme;
using LockscreenGif.ViewModels;
using Microsoft.UI.Xaml;

namespace LockscreenGif.Activation;

public class DefaultActivationHandler : ActivationHandler<LaunchActivatedEventArgs>
{
    private readonly INavigationService _navigationService;
    private readonly IPageService _pageService;

    public DefaultActivationHandler(INavigationService navigationService, IPageService pageService)
    {
        _navigationService = navigationService;
        _pageService = pageService;
    }

    protected override bool CanHandleInternal(LaunchActivatedEventArgs args)
    {
        // None of the ActivationHandlers has handled the activation.
        return _navigationService.Frame?.Content == null;
    }

    protected override async Task HandleInternalAsync(LaunchActivatedEventArgs args)
    {
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");
        var lastPageKey = new WindowStateStore(appData).Load().LastPageKey;
        var targetKey =
            !string.IsNullOrWhiteSpace(lastPageKey) && _pageService.ContainsKey(lastPageKey)
                ? lastPageKey
                : typeof(MainViewModel).FullName!;

        _navigationService.NavigateTo(targetKey, args.Arguments);

        await Task.CompletedTask;
    }
}
