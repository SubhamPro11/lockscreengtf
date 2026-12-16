using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LockscreenGif.Features.LockscreenReliability;

public sealed class LockscreenLibraryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public string SourceType { get; set; } = "Gif";
    public string SourceName { get; set; } = string.Empty;
    public string SettingsSummary { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string? ThumbnailPath { get; set; }
    public long SizeBytes { get; set; }
    public bool IsFavorite { get; set; }
    public string ContentHash { get; set; } = string.Empty;
}

public sealed class LockscreenLibraryData
{
    public int MaxNonFavoriteEntries { get; set; } = 20;
    public long MaxTotalBytes { get; set; } = 1024L * 1024L * 1024L; // 1 GB
    public string? CurrentlyAppliedId { get; set; }
    public List<LockscreenLibraryEntry> Entries { get; set; } = [];
}

public sealed class LockscreenApplyRecord
{
    public DateTimeOffset AppliedAtUtc { get; set; }
    public int OsBuild { get; set; }
    public int? OsUbr { get; set; }
    public SetupCheckLockScreenMode LockScreenMode { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public string? LibraryEntryId { get; set; }
    public string? DismissedForBuildKey { get; set; }
}

public sealed class LockscreenLibraryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _libraryDir;
    private readonly string _mediaDir;
    private readonly string _metadataPath;
    private readonly string _applyRecordPath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private LockscreenLibraryData _data = new();
    private bool _loaded;
    private string? _recoveryNotice;

    public LockscreenLibraryStore(string? libraryDirectory = null)
    {
        _libraryDir =
            libraryDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif", "library");
        _mediaDir = Path.Combine(_libraryDir, "media");
        _metadataPath = Path.Combine(_libraryDir, "lockscreen-library.json");
        _applyRecordPath = Path.Combine(_libraryDir, "apply-record.json");
    }

    public string LibraryDirectory => _libraryDir;

    public async Task<IReadOnlyList<LockscreenLibraryEntry>> GetEntriesAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedUnlocked();
            return _data.Entries.ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<(long TotalBytes, int MaxNonFavorites, long MaxTotalBytes, string? ActiveId)> GetStatsAsync(
        CancellationToken ct = default
    )
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedUnlocked();
            var total = _data.Entries.Sum(e => File.Exists(e.FilePath) ? new FileInfo(e.FilePath).Length : 0L);
            return (total, _data.MaxNonFavoriteEntries, _data.MaxTotalBytes, _data.CurrentlyAppliedId);
        }
        finally
        {
            _lock.Release();
        }
    }

    public string? ConsumeRecoveryNotice()
    {
        var notice = _recoveryNotice;
        _recoveryNotice = null;
        return notice;
    }

    public async Task<LockscreenLibraryEntry> RecordAppliedAsync(
        string preparedGifPath,
        string sourceType,
        string sourceName,
        string settingsSummary,
        LockscreenApplyRecord applyRecord,
        CancellationToken ct = default
    )
    {
        if (string.IsNullOrWhiteSpace(preparedGifPath) || !File.Exists(preparedGifPath))
        {
            throw new FileNotFoundException("Prepared lockscreen GIF was not found.", preparedGifPath);
        }

        var hash = await ComputeSha256HexAsync(preparedGifPath, ct).ConfigureAwait(false);
        var fileInfo = new FileInfo(preparedGifPath);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedUnlocked();
            Directory.CreateDirectory(_mediaDir);

            // Reuse existing entry with same hash if its stored file still exists.
            var existing = _data.Entries.FirstOrDefault(e =>
                string.Equals(e.ContentHash, hash, StringComparison.OrdinalIgnoreCase) && File.Exists(e.FilePath)
            );

            LockscreenLibraryEntry entry;
            if (existing != null)
            {
                existing.CreatedUtc = DateTimeOffset.UtcNow;
                existing.SettingsSummary = settingsSummary;
                _data.Entries.Remove(existing);
                _data.Entries.Insert(0, existing);
                entry = existing;
            }
            else
            {
                var id = Guid.NewGuid().ToString("N")[..12];
                var destPath = Path.Combine(_mediaDir, $"{id}.gif");
                var tmpDest = destPath + ".tmp";
                File.Copy(preparedGifPath, tmpDest, overwrite: true);
                File.Move(tmpDest, destPath, overwrite: true);

                entry = new LockscreenLibraryEntry
                {
                    Id = id,
                    DisplayName = Path.GetFileNameWithoutExtension(string.IsNullOrWhiteSpace(sourceName) ? preparedGifPath : sourceName),
                    CreatedUtc = DateTimeOffset.UtcNow,
                    SourceType = sourceType,
                    SourceName = Path.GetFileName(string.IsNullOrWhiteSpace(sourceName) ? preparedGifPath : sourceName),
                    SettingsSummary = settingsSummary,
                    FilePath = destPath,
                    ThumbnailPath = destPath,
                    SizeBytes = fileInfo.Length,
                    IsFavorite = false,
                    ContentHash = hash,
                };
                _data.Entries.Insert(0, entry);
            }

            _data.CurrentlyAppliedId = entry.Id;
            EnforceLimitsUnlocked();
            SaveDataAtomicUnlocked();

            applyRecord.ContentHash = hash;
            applyRecord.LibraryEntryId = entry.Id;
            SaveApplyRecordAtomicUnlocked(applyRecord);
            return entry;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<LockscreenLibraryEntry?> GetEntryByIdAsync(string? id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedUnlocked();
            return _data.Entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task RenameAsync(string id, string newName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            return;
        }

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedUnlocked();
            var entry = _data.Entries.FirstOrDefault(e => e.Id == id);
            if (entry != null)
            {
                entry.DisplayName = newName.Trim();
                SaveDataAtomicUnlocked();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ToggleFavoriteAsync(string id, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedUnlocked();
            var entry = _data.Entries.FirstOrDefault(e => e.Id == id);
            if (entry != null)
            {
                entry.IsFavorite = !entry.IsFavorite;
                SaveDataAtomicUnlocked();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedUnlocked();
            var entry = _data.Entries.FirstOrDefault(e => e.Id == id);
            if (entry == null)
            {
                return;
            }

            _data.Entries.Remove(entry);
            if (_data.CurrentlyAppliedId == id)
            {
                _data.CurrentlyAppliedId = null;
            }
            TryDeleteFile(entry.FilePath);
            SaveDataAtomicUnlocked();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ClearHistoryAsync(bool includeFavorites = false, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedUnlocked();
            var toRemove = _data.Entries.Where(e => e.Id != _data.CurrentlyAppliedId && (includeFavorites || !e.IsFavorite)).ToList();
            foreach (var entry in toRemove)
            {
                _data.Entries.Remove(entry);
                TryDeleteFile(entry.FilePath);
            }
            SaveDataAtomicUnlocked();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SetLimitsAsync(int maxNonFavoriteEntries, long maxTotalBytes, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureLoadedUnlocked();
            _data.MaxNonFavoriteEntries = Math.Max(1, maxNonFavoriteEntries);
            _data.MaxTotalBytes = Math.Max(10L * 1024 * 1024, maxTotalBytes);
            EnforceLimitsUnlocked();
            SaveDataAtomicUnlocked();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<LockscreenApplyRecord?> LoadApplyRecordAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_applyRecordPath))
            {
                return null;
            }

            var json = File.ReadAllText(_applyRecordPath);
            return JsonSerializer.Deserialize<LockscreenApplyRecord>(json);
        }
        catch
        {
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DismissHealthWarningForBuildAsync(string buildKey, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_applyRecordPath))
            {
                return;
            }

            var record = JsonSerializer.Deserialize<LockscreenApplyRecord>(File.ReadAllText(_applyRecordPath));
            if (record == null)
            {
                return;
            }

            record.DismissedForBuildKey = buildKey;
            SaveApplyRecordAtomicUnlocked(record);
        }
        catch { }
        finally
        {
            _lock.Release();
        }
    }

    private void EnsureLoadedUnlocked()
    {
        if (_loaded)
        {
            return;
        }
        _loaded = true;

        if (!File.Exists(_metadataPath))
        {
            _data = new LockscreenLibraryData();
            return;
        }

        if (TryDeserialize(_metadataPath, out var loaded))
        {
            _data = loaded!;
            return;
        }

        var bakPath = _metadataPath + ".bak";
        if (File.Exists(bakPath) && TryDeserialize(bakPath, out var bakLoaded))
        {
            _data = bakLoaded!;
            _recoveryNotice = "Lockscreen library was restored from backup after an unexpected shutdown.";
            SaveDataAtomicUnlocked();
            return;
        }

        // Move corrupt file aside; never overwrite or delete it.
        try
        {
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            File.Move(_metadataPath, $"{_metadataPath}.corrupt-{stamp}", overwrite: false);
        }
        catch { }

        _data = new LockscreenLibraryData();
        _recoveryNotice = "Lockscreen library metadata could not be read and was reset cleanly.";
        SaveDataAtomicUnlocked();
    }

    private static bool TryDeserialize(string path, out LockscreenLibraryData? data)
    {
        data = null;
        try
        {
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            data = JsonSerializer.Deserialize<LockscreenLibraryData>(text);
            return data != null;
        }
        catch
        {
            return false;
        }
    }

    private void EnforceLimitsUnlocked()
    {
        var maxNonFav = Math.Max(1, _data.MaxNonFavoriteEntries);
        var nonFavs = _data.Entries.Where(e => !e.IsFavorite && e.Id != _data.CurrentlyAppliedId).OrderBy(e => e.CreatedUtc).ToList();

        while (_data.Entries.Count(e => !e.IsFavorite) > maxNonFav && nonFavs.Count > 0)
        {
            var victim = nonFavs[0];
            nonFavs.RemoveAt(0);
            _data.Entries.Remove(victim);
            TryDeleteFile(victim.FilePath);
        }

        long TotalSize() => _data.Entries.Sum(e => e.SizeBytes);

        // Enforce size cap by evicting oldest non-favorites (never active item).
        if (TotalSize() > _data.MaxTotalBytes)
        {
            foreach (var victim in nonFavs.ToList())
            {
                if (TotalSize() <= _data.MaxTotalBytes)
                {
                    break;
                }
                _data.Entries.Remove(victim);
                TryDeleteFile(victim.FilePath);
            }
        }
    }

    private void SaveDataAtomicUnlocked()
    {
        Directory.CreateDirectory(_libraryDir);
        var json = JsonSerializer.Serialize(_data, JsonOptions);
        var tmp = _metadataPath + ".tmp";
        var bak = _metadataPath + ".bak";
        File.WriteAllText(tmp, json);
        if (File.Exists(_metadataPath))
        {
            File.Copy(_metadataPath, bak, overwrite: true);
        }
        File.Move(tmp, _metadataPath, overwrite: true);
    }

    private void SaveApplyRecordAtomicUnlocked(LockscreenApplyRecord record)
    {
        Directory.CreateDirectory(_libraryDir);
        var json = JsonSerializer.Serialize(record, JsonOptions);
        var tmp = _applyRecordPath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, _applyRecordPath, overwrite: true);
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }

    private static async Task<string> ComputeSha256HexAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
