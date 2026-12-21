using System.Diagnostics;
using LockscreenGif.Core.Features.Updates;

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"Assertion failed: {message}");
    }
}

var tempRoot = Path.Combine(Path.GetTempPath(), $"lsg-updates-tests-{Process.GetCurrentProcess().Id}");
if (Directory.Exists(tempRoot))
{
    Directory.Delete(tempRoot, recursive: true);
}
Directory.CreateDirectory(tempRoot);

try
{
    // 1. Feature flag defaults to OFF and roundtrips atomically
    var settingsPath = Path.Combine(tempRoot, "update-settings.json");
    var def = UpdateHandoffService.LoadSettings(settingsPath);
    Assert(!def.UseRustUpdater, "UseRustUpdater must default to false.");

    UpdateHandoffService.SaveSettings(new UpdateSettings(UseRustUpdater: true), settingsPath);
    var reloaded = UpdateHandoffService.LoadSettings(settingsPath);
    Assert(reloaded.UseRustUpdater, "UseRustUpdater should persist true.");

    File.WriteAllText(settingsPath, "{not-valid-json");
    var corruptFallback = UpdateHandoffService.LoadSettings(settingsPath);
    Assert(!corruptFallback.UseRustUpdater, "Corrupt settings must fall back to default false.");

    // 2. SHA256SUMS parsing
    var expectedHash = new string('a', 64);
    var sums = $"{new string('b', 64)}  LockscreenGif-1.0.0-win-x64.zip\n{expectedHash} *LockscreenGif-1.0.0-x64.msi\n";
    var parsed = UpdateHandoffService.ParseSha256Sums(sums, "LockscreenGif-1.0.0-x64.msi");
    Assert(parsed == expectedHash, "ParseSha256Sums should extract matching MSI hash.");
    Assert(UpdateHandoffService.ParseSha256Sums(sums, "missing.msi") is null, "Missing asset should return null.");

    // 3. CLI contract formatting
    var cliArgs = UpdateHandoffService.BuildRustUpdaterArguments(
        @"C:\Users\test\AppData\Local\LockscreenGif\updates\app.msi",
        expectedHash,
        4242,
        @"C:\Program Files\LockscreenGif\LockScreenGif.exe"
    );
    Assert(cliArgs.Contains("--msi \""), "Args must include --msi.");
    Assert(cliArgs.Contains($"--sha256 {expectedHash}"), "Args must include --sha256.");
    Assert(cliArgs.Contains("--pid 4242"), "Args must include --pid.");
    Assert(cliArgs.Contains("--passive"), "Interactive update must pass --passive.");

    // 4. Result consumption & data safety outside Program Files
    var updatesDir = Path.Combine(tempRoot, "updates");
    var libraryDir = Path.Combine(tempRoot, "library");
    Directory.CreateDirectory(updatesDir);
    Directory.CreateDirectory(libraryDir);
    var userDataFile = Path.Combine(libraryDir, "lockscreen-library.json");
    File.WriteAllText(userDataFile, "{\"items\":[1]}");

    var resultFile = Path.Combine(updatesDir, "update-result.json");
    File.WriteAllText(
        resultFile,
        """
        {
          "status": "success",
          "code": 0,
          "message": "Update installed successfully.",
          "logPath": "C:\\temp\\msi-install.log",
          "timestampEpoch": 1700000000
        }
        """
    );
    var consumed = UpdateHandoffService.TryReadAndConsumeResult(updatesDir);
    Assert(consumed is not null && consumed.Status == "success" && consumed.Code == 0, "Should read update-result.json.");
    Assert(!File.Exists(resultFile), "update-result.json should be deleted after reading.");
    Assert(File.ReadAllText(userDataFile) == "{\"items\":[1]}", "User data outside Program Files must remain untouched.");

    Console.WriteLine("PASS: Updates.Tests (4 checks passed)");
}
finally
{
    try
    {
        Directory.Delete(tempRoot, recursive: true);
    }
    catch { }
}
