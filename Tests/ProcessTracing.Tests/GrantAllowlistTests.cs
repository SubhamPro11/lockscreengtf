using LockscreenGif.Privileged.Helper;

namespace ProcessTracing.Tests;

internal static class GrantAllowlistTests
{
    public static void Run()
    {
        const string root = @"C:\ProgramData\Microsoft\Windows\SystemData\S-1-5-21-1000\ReadOnly";
        string[] allowlist = [root];

        var acceptedRoot = HelperPathAllowlist.ValidateGrantPath(root, allowlist);
        Program.Check(
            string.Equals(acceptedRoot, root, StringComparison.OrdinalIgnoreCase),
            "HelperPathAllowlist accepts exact allowed root"
        );

        var acceptedChild = HelperPathAllowlist.ValidateGrantPath($@"{root}\LockScreen_A\LockScreen.jpg", allowlist);
        Program.Check(
            string.Equals(acceptedChild, $@"{root}\LockScreen_A\LockScreen.jpg", StringComparison.OrdinalIgnoreCase),
            "HelperPathAllowlist accepts child under allowed root"
        );

        AssertThrows<UnauthorizedAccessException>(
            () => HelperPathAllowlist.ValidateGrantPath($@"{root}\..\OtherUser\LockScreen.jpg", allowlist),
            "HelperPathAllowlist rejects .. traversal outside allowed root"
        );

        AssertThrows<UnauthorizedAccessException>(
            () => HelperPathAllowlist.ValidateGrantPath(@"C:\Windows\System32\drivers\etc\hosts", allowlist),
            "HelperPathAllowlist rejects unrelated system path"
        );

        AssertThrows<InvalidDataException>(
            () => HelperPathAllowlist.ValidateGrantPath(@"LockScreen\LockScreen.jpg", allowlist),
            "HelperPathAllowlist rejects relative path"
        );

        AssertThrows<UnauthorizedAccessException>(
            () => HelperPathAllowlist.ValidateGrantPath($@"{root}Extra\LockScreen.jpg", allowlist),
            "HelperPathAllowlist enforces trailing separator boundary"
        );
    }

    private static void AssertThrows<TException>(Action action, string label)
        where TException : Exception
    {
        try
        {
            action();
            throw new InvalidOperationException($"Expected {typeof(TException).Name} for: {label}");
        }
        catch (TException)
        {
            Program.Check(true, label);
        }
    }
}
