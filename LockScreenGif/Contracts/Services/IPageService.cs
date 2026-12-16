namespace LockscreenGif.Contracts.Services;

public interface IPageService
{
    Type GetPageType(string key);

    bool ContainsKey(string key);
}
